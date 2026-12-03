using System.Text.Json;
using MatCloud.Contract;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;

namespace ThixSense.Tests;

/// <summary>
/// The sync with MatCloud's general sync against <see cref="FakeCloud"/>: two computers (two data folders, names and computer ids) that share
/// their alerts – new, changed, deleted (a tombstone until the cloud has it) –, see each other's status (ComputerEntry) and logs, keep their
/// own sensor preferences and never send a path; the sign-in with a password and in the browser.
/// </summary>
public sealed class SyncTests : IDisposable
{
    private const string Server = "https://cloud.example.test";

    private static readonly DateTimeOffset Start = new(2026, 11, 30, 13, 0, 0, TimeSpan.Zero);

    private readonly TestData _data = new();
    private readonly FakeCloud _cloud = new();
    private readonly Device _anna;
    private readonly Device _macbook;

    public SyncTests()
    {
        CloudClient.HandlerForTests = () => _cloud;
        _anna = new Device(Path.Combine(_data.Folder, "anna-pc"), "ANNA-PC", SampleData.DesktopId);
        _macbook = new Device(Path.Combine(_data.Folder, "macbook"), "ANNAS-MACBOOK", SampleData.MacBookId);
    }

    public void Dispose()
    {
        AppInfo.Pin(null);
        _data.Dispose();
    }

    [Fact]
    public async Task Two_computers_share_an_alert_and_a_delete_leaves_a_tombstone_until_the_cloud_has_it()
    {
        _anna.Use();
        var rule = AlertService.Create(new AlertInput { Name = "CPU zu heiß", Role = SensorRole.CpuTemperature, Threshold = 90, DurationSeconds = 10 });
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        await _macbook.ConnectAsync();
        await _macbook.SyncAsync();
        var seen = Assert.Single(AlertService.List());
        Assert.Equal(("CPU zu heiß", SensorRole.CpuTemperature, 90d), (seen.Name, seen.Role, seen.Threshold));
        Assert.Equal(SyncState.Synced, seen.SyncState);

        // changed on the MacBook, seen on the desktop
        AlertService.Update(seen.Id, AlertService.ToInput(seen) with { Threshold = 85 });
        await _macbook.SyncAsync();
        await _anna.SyncAsync();
        Assert.Equal(85, Assert.Single(AlertService.List()).Threshold);

        // deleted on the desktop while it is offline: a tombstone stays, goes up with the next round, and the MacBook loses the rule
        AlertService.Delete(rule.Id);
        Assert.True(SenseStore.StateOf(EntityKind.Alert, rule.Id)!.Value.IsDeleted);
        Assert.Contains(SenseStore.Pending(10), row => row.Id == rule.Id && row.IsDeleted);
        await _anna.SyncAsync();
        Assert.Null(SenseStore.StateOf(EntityKind.Alert, rule.Id));
        Assert.True(_cloud.Items.Values.Single(item => item.Key == rule.Id.ToString("D")).IsDeleted);
        await _macbook.SyncAsync();
        Assert.Empty(AlertService.List());
    }

    [Fact]
    public async Task Every_computer_sees_the_status_and_the_logs_of_the_others_but_keeps_its_own_preferences()
    {
        _anna.Use();
        _data.UseDemo(DemoComputer.Desktop, ticks: 3, start: Start);
        SensorPreferenceService.SetFavorite("demo/cpu/temperature/package", true);
        LogService.Start(new LogOptions { Name = "Kurz", SensorKeys = ["demo/cpu/temperature/package"], IntervalMs = 1000 });
        for (var second = 3; second < 8; second++)
        {
            AppClock.Pin(Start.AddSeconds(second));
            SensorHub.PollOnceForTests();
        }

        var log = LogService.Stop()!;
        await _anna.ConnectAsync();
        Assert.True(ComputerService.IsSharing);
        Assert.True(ComputerService.ShareNow());
        await _anna.SyncAsync();

        await _macbook.ConnectAsync();
        SensorHub.Stop();
        await _macbook.SyncAsync();
        var desktop = Assert.Single(ComputerService.List());
        Assert.Equal(("ANNA-PC", SampleData.DesktopId, "AMD Ryzen 9 7950X 16-Core Processor"), (desktop.Name, desktop.Id, desktop.Cpu));
        Assert.True(desktop.Values.ContainsKey(SensorRole.CpuTemperature));
        Assert.Equal(64, desktop.MemoryGb);

        // the log came with its samples, the file stayed on the desktop
        var seenLog = Assert.Single(LogService.List());
        Assert.Equal(("Kurz", "ANNA-PC", 5L), (seenLog.Name, seenLog.ComputerName, seenLog.SampleCount));
        Assert.Equal("", seenLog.FileName);
        Assert.Equal(5, LogService.ReadSamples(seenLog).Times.Count);
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains(_data.Folder.Replace("\\", "\\\\", StringComparison.Ordinal), StringComparison.Ordinal) == true);
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Data?.Contains(Path.GetFileName(log.FileName), StringComparison.Ordinal) == true);

        // the preferences of the desktop are its own row: the MacBook has none of its own
        Assert.Empty(SensorPreferenceService.Get().Sensors);
        Assert.Single(_cloud.Items.Values, item => item.Collection == "preferences");
        Assert.Equal(["computers", "logs", "preferences"], _cloud.Items.Values.Select(item => item.Collection).Distinct().Order());
    }

    [Fact]
    public async Task The_items_in_the_cloud_are_the_records_as_json_in_their_collection()
    {
        _anna.Use();
        var rule = AlertService.Create(new AlertInput
        {
            Name = "GPU", SensorKey = "demo/gpu/temperature/hotspot", SensorName = "GPU-Hotspot", Kind = SensorKind.Temperature, Threshold = 83,
            ComputerId = SampleData.DesktopId,
        });
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        var item = Assert.Single(_cloud.Items.Values, candidate => candidate.Collection == "alerts");
        Assert.Equal(rule.Id.ToString("D"), item.Key);
        using var json = JsonDocument.Parse(item.Data!);
        Assert.Equal("Above", json.RootElement.GetProperty("comparison").GetString());
        Assert.Equal("Temperature", json.RootElement.GetProperty("kind").GetString());
        Assert.Equal(83, json.RootElement.GetProperty("threshold").GetDouble());
        Assert.Equal(SampleData.DesktopId.ToString("D"), json.RootElement.GetProperty("computerId").GetString());
        Assert.False(json.RootElement.TryGetProperty("syncState", out _));
        Assert.Contains("ThixSense/1.0.0", _cloud.UserAgents.First());
        Assert.Contains("sense", _cloud.UserAgents.First());
    }

    [Fact]
    public async Task Two_computers_that_delete_the_same_alert_settle_and_sync_no_more()
    {
        AppClock.Pin(Start);
        _anna.Use();
        var first = AlertService.Create(new AlertInput { Name = "Eins", Role = SensorRole.CpuLoad, Threshold = 90 });
        var second = AlertService.Create(new AlertInput { Name = "Zwei", Role = SensorRole.CpuLoad, Threshold = 95 });
        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        await _macbook.ConnectAsync();
        await _macbook.SyncAsync();

        // the desktop deletes the first while it is offline; the MacBook deletes it four minutes later and syncs first
        AppClock.Pin(Start.AddMinutes(1));
        _anna.Use();
        AlertService.Delete(first.Id);
        AppClock.Pin(Start.AddMinutes(5));
        _macbook.Use();
        AlertService.Delete(first.Id);
        await _macbook.SyncAsync();

        // the pull brings the newer delete: the desktop's own delete is settled (it never goes up again)
        await _anna.SyncAsync();
        Assert.Null(SenseStore.StateOf(EntityKind.Alert, first.Id));
        Assert.Empty(SenseStore.Pending(10));

        // the same with the second, but the newer delete reaches the cloud after the desktop's pull: its push loses, and is settled all the same
        AppClock.Pin(Start.AddMinutes(6));
        _anna.Use();
        AlertService.Delete(second.Id);
        AppClock.Pin(Start.AddMinutes(7));
        _macbook.Use();
        AlertService.Delete(second.Id);
        await _macbook.SyncAsync();
        _anna.Use();
        SettingsService.UpdateCloud(cloud => cloud with { LastRevision = _cloud.Revision });
        await _anna.SyncAsync();
        Assert.Empty(SenseStore.Pending(10));
        Assert.Null(SenseStore.StateOf(EntityKind.Alert, second.Id));
        Assert.All(_cloud.Items.Values.Where(item => item.Collection == "alerts"), item => Assert.True(item.IsDeleted));
    }

    [Fact]
    public async Task Signing_in_sends_only_what_this_computer_writes()
    {
        _anna.Use();

        // rows of another computer that came with an account signed in before
        var now = AppClock.Stamp();
        SenseStore.Save(new ComputerEntry { Id = SampleData.MacBookId, CreateDate = now, UpdateDate = now, Name = "ANNAS-MACBOOK" }, SyncState.Synced);
        SenseStore.Save(new SensorPreferences { Id = SampleData.MacBookId, CreateDate = now, UpdateDate = now }, SyncState.Synced);
        SenseStore.Save(new LogSession { CreateDate = now, UpdateDate = now, Name = "Fremd", ComputerId = SampleData.MacBookId, Start = now, End = now }, SyncState.Synced);

        // and of this one (synced with that account too)
        SenseStore.Save(new LogSession { CreateDate = now, UpdateDate = now, Name = "Eigen", ComputerId = SampleData.DesktopId, Start = now, End = now }, SyncState.Synced);
        SenseStore.Save(new SensorPreferences { Id = SampleData.DesktopId, CreateDate = now, UpdateDate = now }, SyncState.Synced);
        SenseStore.Save(new AlertRule { CreateDate = now, UpdateDate = now, Name = "Heiß", Role = SensorRole.CpuTemperature, Threshold = 90 }, SyncState.Synced);

        await _anna.ConnectAsync();
        await _anna.SyncAsync();
        Assert.DoesNotContain(_cloud.Items.Values, item => item.Key == SampleData.MacBookId.ToString("D"));
        var log = Assert.Single(_cloud.Live("logs"));
        Assert.Contains("\"name\":\"Eigen\"", log.Data);
        Assert.Contains(_cloud.Live("preferences"), item => item.Key == SampleData.DesktopId.ToString("D"));
        Assert.Single(_cloud.Live("alerts"));
        Assert.Empty(SenseStore.Pending(10));
    }

    [Fact]
    public async Task A_log_too_large_with_its_samples_goes_to_the_cloud_without_them()
    {
        _anna.Use();
        var now = AppClock.Stamp();
        var huge = new LogSession
        {
            CreateDate = now, UpdateDate = now, Name = "Lang", ComputerId = SampleData.DesktopId, ComputerName = "ANNA-PC", Start = now, End = now.AddHours(3),
            SampleCount = 10_800, Sensors = [new LoggedSensor("k", "CPU", "AMD", SensorKind.Temperature, 40, 90, 61)],
            Samples = new string('A', SyncContract.MaxDataLength),
        };
        SenseStore.Save(huge);
        await _anna.ConnectAsync();
        await _anna.SyncAsync();

        var item = Assert.Single(_cloud.Live("logs"));
        using var json = JsonDocument.Parse(item.Data!);
        Assert.Equal("Lang", json.RootElement.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("samples").ValueKind);
        Assert.Equal(SyncState.Synced, LogService.Get(huge.Id)!.SyncState);
    }

    [Fact]
    public async Task Signing_in_in_the_browser_waits_for_the_code_to_be_confirmed()
    {
        _anna.Use();
        var codes = new List<string>();
        var opened = new List<string>();
        var task = SyncService.ConnectInBrowserAsync(Server, "ANNA-PC", start => codes.Add(start.Code), opened.Add);
        while (codes.Count == 0)
        {
            await Task.Delay(10);
        }

        _cloud.Approve(codes[0]);
        Assert.True(await task);
        Assert.True(SettingsService.Get().Cloud.IsConnected);
        Assert.Single(opened);
        await SyncService.DisconnectAsync();
        Assert.False(SettingsService.Get().Cloud.IsConnected);
    }

    [Fact]
    public async Task A_wrong_password_shows_at_its_field()
    {
        _anna.Use();
        var error = await Assert.ThrowsAsync<BusinessException>(() => SyncService.ConnectAsync(Server, FakeCloud.UserName, "falsch", "ANNA-PC"));
        Assert.Equal("Password", error.Field);
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableCloud");
        await Assert.ThrowsAsync<BusinessException>(() => SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, "ANNA-PC"));
    }

    /// <summary>One computer: its own data folder, name and id. <see cref="Use"/> switches the process over to it.</summary>
    private sealed class Device(string folder, string name, Guid id)
    {
        public void Use()
        {
            SyncService.Stop();
            SenseStore.Close();
            AppPaths.UseDirectoryForTests(folder);
            Directory.CreateDirectory(folder);
            SettingsStore.Reset();
            AppInfo.Pin("1.0.0", "release", 1, name);
            ComputerService.UseComputerIdForTests(id);
            AlertService.ResetForTests();
            SensorPreferenceService.ResetForTests();
        }

        public async Task ConnectAsync()
        {
            Use();
            await SyncService.ConnectAsync(Server, FakeCloud.UserName, FakeCloud.Password, name);
            SyncService.Stop(); // the tests sync step by step
        }

        public async Task SyncAsync()
        {
            Use();
            await SyncService.SyncOnceAsync();
        }
    }
}
