using System.Diagnostics;
using Avalonia.Headless.XUnit;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;
using static ThixSense.Tests.UiHarness;
using static ThixSense.Tests.UiLoop;

namespace ThixSense.Tests;

/// <summary>
/// What the computer is made of is read off the UI thread (system_profiler takes seconds on a Mac): the window opens at once, the pages say that
/// the summary is read and show it when it is there; the uptime is kept as the boot time, so "Läuft seit" stays right for days.
/// </summary>
public sealed class SystemSummaryUiTests
{
    [AvaloniaFact]
    public void The_pages_never_wait_for_the_summary_and_show_it_when_it_is_read()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 2, start: Start);
        using var release = new ManualResetEventSlim();
        var summary = new DemoSensorSource().Summary;
        SystemInfoService.UseSummary(null);
        SystemInfoService.ReaderForTests = () =>
        {
            release.Wait(TimeSpan.FromSeconds(20));
            return summary;
        };
        try
        {
            // the slow reader holds its answer: the window, the overview and the page System come anyway
            var watch = Stopwatch.StartNew();
            var window = Open();
            window.ShowSystem();
            Settle(window);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"the UI waited {watch.Elapsed}");
            var page = window.SystemPage;
            Assert.True(page.IsLoading);
            Assert.False(page.CopyButton.IsEnabled);
            Assert.False(page.SaveTo(Path.Combine(data.Folder, "bericht.txt")));
            Assert.Null(SystemInfoService.TryGet());
            Save(window, "system-loading");
            window.ShowOverview();
            Settle(window);
            Assert.Contains("Systemdaten werden eingelesen", window.OverviewPage.SubtitleText);

            // the reader answers: the overview and the page System show the summary without being asked again
            release.Set();
            WaitFor(window, () => !window.OverviewPage.SubtitleText.Contains("eingelesen", StringComparison.Ordinal));
            Assert.Contains("Windows 11 Pro", window.OverviewPage.SubtitleText);
            window.ShowSystem();
            Settle(window);
            Assert.False(page.IsLoading);
            Assert.True(page.CopyButton.IsEnabled);
            Assert.Contains("Prozessor", page.Summary.TabNames);
            Assert.True(page.SaveTo(Path.Combine(data.Folder, "bericht.txt")));
            window.Close();
        }
        finally
        {
            release.Set();
            SystemInfoService.ReaderForTests = null;
        }
    }

    [AvaloniaFact]
    public void The_uptime_counts_on_from_the_boot_time_and_another_computer_tells_when_it_shared_it()
    {
        using var data = new TestData();
        var read = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
        AppClock.Pin(read);
        var summary = new DemoSensorSource().Summary;
        SystemInfoService.UseSummary(null);
        SystemInfoService.ReaderForTests = () => summary with { Os = summary.Os! with { Uptime = TimeSpan.FromMinutes(2) } };
        try
        {
            Assert.Equal(TimeSpan.FromMinutes(2), SystemInfoService.Get().Os!.Uptime);
            Assert.Equal(read.AddMinutes(-2), SystemInfoService.Get().Os!.BootTime);

            // three days later the kept summary tells the uptime of now – the page, the report and the status shared with the cloud
            AppClock.Pin(read.AddDays(3).AddHours(5));
            Assert.Equal(new TimeSpan(3, 5, 2, 0), SystemInfoService.TryGet()!.Os!.Uptime);
            Assert.Equal(new TimeSpan(3, 5, 2, 0), ComputerService.BuildThisComputer().Summary.Os!.Uptime);
            var view = new SummaryView();
            view.Show(SystemInfoService.TryGet()!);
            Assert.Equal("3 Tagen, 5 Std.", view.FactsOf(SummaryView.OsTab).Single(fact => fact.Label == "Läuft seit").Value);

            // another computer: its uptime when it shared the summary, with that moment
            var shared = read.AddDays(1);
            view.Show(SystemInfoService.TryGet()!, sharedAt: shared);
            Assert.Equal($"1 Tag, 0 Std. (Stand {Ui.FormatTime(shared)})", view.FactsOf(SummaryView.OverviewTab).Single(fact => fact.Label == "Läuft seit").Value);
        }
        finally
        {
            SystemInfoService.ReaderForTests = null;
        }

        Assert.Equal("1 Tag, 4 Std.", SummaryView.Uptime(new TimeSpan(1, 4, 0, 0)));
        Assert.Equal("5 Tagen, 6 Std.", SummaryView.Uptime(new TimeSpan(5, 6, 30, 0)));
        Assert.Equal("2 Std. 5 Min.", SummaryView.Uptime(new TimeSpan(2, 5, 0)));
    }
}
