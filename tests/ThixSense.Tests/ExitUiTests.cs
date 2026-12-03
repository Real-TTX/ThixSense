using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using static ThixSense.Tests.UiHarness;

namespace ThixSense.Tests;

/// <summary>
/// How ThixSense ends: the window's own close only hides it, but when the system ends the session (macOS: Beenden in the menu or the Dock, logout;
/// Windows: sign-out, shutdown) the window lets go and the clean end runs – the running log gets its end and its statistics.
/// </summary>
public sealed class ExitUiTests
{
    [AvaloniaFact]
    public void The_window_hides_on_its_own_close_but_lets_the_system_end_the_application()
    {
        Assert.True(MainWindow.HidesInsteadOfClosing(WindowCloseReason.WindowClosing, isExiting: false));
        Assert.True(MainWindow.HidesInsteadOfClosing(WindowCloseReason.Undefined, isExiting: false));
        Assert.False(MainWindow.HidesInsteadOfClosing(WindowCloseReason.ApplicationShutdown, isExiting: false));
        Assert.False(MainWindow.HidesInsteadOfClosing(WindowCloseReason.OSShutdown, isExiting: false));
        Assert.False(MainWindow.HidesInsteadOfClosing(WindowCloseReason.WindowClosing, isExiting: true));

        using var data = new TestData();
        var window = Open();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Close();
        Settle(window);
        Assert.False(closed);
        Assert.False(window.IsVisible);
        window.IsExiting = true;
        window.Close();
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void A_shutdown_of_the_system_ends_the_running_log_with_its_statistics()
    {
        using var data = new TestData();
        data.UseDemo(ticks: 1, start: Start);
        var log = LogService.Start(new LogOptions { Name = "Über Nacht", IntervalMs = 1000 });
        Tick(count: 5);

        // the platform's request (what Avalonia raises for Cmd+Q, the Dock, a logout or WM_QUERYENDSESSION) – an App of its own, the test app stays as it is
        var request = new ShutdownRequestedEventArgs();
        new App().OnShutdownRequested(null, request);

        Assert.False(request.Cancel);
        Assert.False(LogService.IsRunning);
        var ended = LogService.Get(log.Id)!;
        Assert.NotNull(ended.End);
        Assert.True(ended.SampleCount >= 4);
        Assert.Contains(ended.Sensors, sensor => sensor.Maximum > 0);
    }
}
