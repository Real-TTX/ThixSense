using Avalonia.Controls;
using Avalonia.Threading;
using ThixSense.Core.Business;
using ThixSense.Core.Models;

namespace ThixSense.Controls;

/// <summary>
/// Lets a control follow the ticks of the sensor hub while it is on screen: the hub raises <see cref="SensorHub.Updated"/> on its own thread, the
/// follower posts the update to the UI thread – at most one waiting at a time (ticks that come while one waits are taken up by it: it reads
/// <see cref="SensorHub.Current"/>) – and stops listening when the control leaves the screen (a page not shown costs nothing). Several on one page
/// work.
/// </summary>
internal sealed class HubFollower
{
    private readonly Action<SensorSnapshot> _update;
    private int _pending;

    private HubFollower(Action<SensorSnapshot> update)
    {
        _update = update;
    }

    /// <summary>How many updates ran (tests).</summary>
    public int Updates { get; private set; }

    /// <summary>Follows the hub with <paramref name="update"/> while <paramref name="control"/> is attached (and once when it is attached).</summary>
    public static HubFollower Attach(Control control, Action<SensorSnapshot> update)
    {
        var follower = new HubFollower(update);
        control.AttachedToVisualTree += (_, _) =>
        {
            SensorHub.Updated += follower.OnUpdated;
            follower.Run();
        };
        control.DetachedFromVisualTree += (_, _) => SensorHub.Updated -= follower.OnUpdated;
        return follower;
    }

    private void OnUpdated(object? sender, SensorSnapshot snapshot)
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1)
        {
            return;
        }

        Dispatcher.UIThread.Post(Run, DispatcherPriority.Background);
    }

    private void Run()
    {
        Interlocked.Exchange(ref _pending, 0);
        Updates++;
        _update(SensorHub.Current);
    }
}
