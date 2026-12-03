using System.Diagnostics;
using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// One channel of an IOReport delta with its values read out (pure data): <see cref="Integer"/> for a simple channel (an energy counter in
/// <see cref="Unit"/>: mJ, uJ, nJ), <see cref="States"/> for a state channel (residency per performance state, in order).
/// </summary>
internal sealed record IOReportChannel(string Group, string SubGroup, string Name, string Unit, long? Integer = null,
    IReadOnlyList<(string Name, long Residency)>? States = null)
{
    public const int FormatSimple = 1;
    public const int FormatState = 2;
}

/// <summary>One IOReport interval: the channels and the real seconds between the two samples.</summary>
internal sealed record IOReportInterval(IReadOnlyList<IOReportChannel> Channels, double Seconds);

/// <summary>
/// An IOReport subscription (libIOReport, private, no root – what macmon does). Groups: ("Energy Model", all) – CPU/GPU/ANE/DRAM energy;
/// ("CPU Stats", "CPU Core Performance States") – residencies per core; ("GPU Stats", "GPU Performance States") – the GPU residencies (channel
/// "GPUPH"). A VM has none of these groups: <see cref="TryCreate"/> returns null (an empty selection is never subscribed: it fails).
/// <see cref="Sample"/> keeps the previous raw sample and returns the interval since then (at least 100 ms); the first call only takes the baseline.
/// IOReportIterate takes a block (not callable from C#): this walks the "IOReportChannels" CFArray of the delta instead and reads each channel with
/// the getters, checking the format first. Nothing a getter returns is released; the samples and the delta are.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class IOReportSampler : IDisposable
{
    /// <summary>A longer awake interval (the hub stalled) is dropped like one over a sleep: a new baseline is kept.</summary>
    private const double MaximumSeconds = 60;

    private nint _subscription;
    /// <summary>
    /// The subscribed channels (out-parameter of IOReportCreateSubscription). Never released: who owns it is undocumented (macmon and stats
    /// never release it either). Leaving one dictionary per source is harmless; releasing a reference the subscription still holds would
    /// crash when the subscription goes.
    /// </summary>
    private nint _channels;
    private nint _previous;
    private long _previousTimestamp;

    private IOReportSampler(nint subscription, nint channels)
    {
        _subscription = subscription;
        _channels = channels;
    }

    public static bool IsAvailable { get; } =
        MacNative.HasExport(MacNative.IOReportLibrary, "IOReportCopyChannelsInGroup")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportMergeChannels")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportCreateSubscription")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportCreateSamples")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportCreateSamplesDelta")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportChannelGetGroup")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportChannelGetSubGroup")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportChannelGetChannelName")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportChannelGetUnitLabel")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportChannelGetFormat")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportSimpleGetIntegerValue")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportStateGetCount")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportStateGetNameForIndex")
        && MacNative.HasExport(MacNative.IOReportLibrary, "IOReportStateGetResidency");

    /// <summary>A subscription to the groups that exist on this Mac, or null (none exists, or the library is missing).</summary>
    public static IOReportSampler? TryCreate(IEnumerable<(string Group, string? SubGroup)> groups)
    {
        if (!IsAvailable)
        {
            return null;
        }

        nint merged = 0;
        try
        {
            foreach (var (group, subGroup) in groups)
            {
                var channels = CopyChannels(group, subGroup);
                if (channels == 0)
                {
                    continue;
                }

                if (CoreFoundation.ArrayItems(CoreFoundation.GetValue(channels, "IOReportChannels")).Length > 0)
                {
                    if (merged == 0)
                    {
                        merged = MacNative.CFDictionaryCreateMutableCopy(0, 0, channels);
                    }
                    else
                    {
                        MacNative.IOReportMergeChannels(merged, channels, 0);
                    }
                }

                CoreFoundation.Release(channels);
            }

            if (merged == 0)
            {
                return null;
            }

            nint subscribed = 0;
            var subscription = MacNative.IOReportCreateSubscription(0, merged, &subscribed, 0, 0);
            if (subscription == 0 || subscribed == 0)
            {
                CoreFoundation.Release(subscription); // the out-parameter is never released: see _channels
                return null;
            }

            // sampled with the subscription's own dictionary: unsupported channels may be left out of it (macmon)
            return new IOReportSampler(subscription, subscribed);
        }
        finally
        {
            CoreFoundation.Release(merged);
        }
    }

    /// <summary>The subscribed channels (group, sub group, name) without values – what this Mac offers.</summary>
    public List<IOReportChannel> SubscribedChannels() => ReadChannels(_channels, withValues: false);

    /// <summary>
    /// The interval since the baseline (<see cref="MacSensorMath.ClassifyWindow"/>): Full with the interval (null when the delta failed);
    /// TooShort when it is shorter than 100 ms – the baseline stays (the poll right after a new discovery: energy over a few milliseconds is
    /// noise); Baseline on the first call, after a sleep (<paramref name="afterSleep"/>: the energy counted during the sleep is not divided by
    /// the awake seconds), after a gap of more than a minute or when sampling failed.
    /// </summary>
    public (CounterWindowKind Kind, IOReportInterval? Interval) Sample(bool afterSleep)
    {
        var current = MacNative.IOReportCreateSamples(_subscription, _channels, 0);
        var timestamp = Stopwatch.GetTimestamp();
        if (current == 0)
        {
            return (CounterWindowKind.Baseline, null);
        }

        var seconds = _previous == 0 ? 0 : Stopwatch.GetElapsedTime(_previousTimestamp, timestamp).TotalSeconds;
        var kind = MacSensorMath.ClassifyWindow(_previous != 0, seconds, afterSleep || seconds > MaximumSeconds);
        if (kind == CounterWindowKind.TooShort)
        {
            CoreFoundation.Release(current);
            return (kind, null);
        }

        var previous = _previous;
        _previous = current;
        _previousTimestamp = timestamp;
        nint delta = 0;
        try
        {
            if (kind == CounterWindowKind.Baseline)
            {
                return (kind, null);
            }

            delta = MacNative.IOReportCreateSamplesDelta(previous, current, 0);
            return (kind, delta == 0 ? null : new IOReportInterval(ReadChannels(delta, withValues: true), seconds));
        }
        finally
        {
            CoreFoundation.Release(delta);
            CoreFoundation.Release(previous);
        }
    }

    public void Dispose()
    {
        CoreFoundation.Release(_previous);
        CoreFoundation.Release(_subscription);
        _previous = 0;
        _channels = 0;
        _subscription = 0;
    }

    private static nint CopyChannels(string group, string? subGroup)
    {
        var cfGroup = CoreFoundation.CreateString(group);
        var cfSubGroup = subGroup is null ? 0 : CoreFoundation.CreateString(subGroup);
        try
        {
            return MacNative.IOReportCopyChannelsInGroup(cfGroup, cfSubGroup, 0, 0, 0);
        }
        finally
        {
            CoreFoundation.Release(cfGroup);
            CoreFoundation.Release(cfSubGroup);
        }
    }

    /// <summary>The channels of a sample, a delta or the subscription; values only when asked (and only of the formats that carry them).</summary>
    private static List<IOReportChannel> ReadChannels(nint dictionary, bool withValues)
    {
        var channels = new List<IOReportChannel>();
        foreach (var item in CoreFoundation.ArrayItems(CoreFoundation.GetValue(dictionary, "IOReportChannels")))
        {
            if (!CoreFoundation.IsDictionary(item))
            {
                continue;
            }

            var channel = new IOReportChannel(
                CoreFoundation.ToText(MacNative.IOReportChannelGetGroup(item)) ?? "",
                CoreFoundation.ToText(MacNative.IOReportChannelGetSubGroup(item)) ?? "",
                CoreFoundation.ToText(MacNative.IOReportChannelGetChannelName(item)) ?? "",
                (CoreFoundation.ToText(MacNative.IOReportChannelGetUnitLabel(item)) ?? "").Trim());
            if (withValues)
            {
                channel = WithValues(channel, item);
            }

            channels.Add(channel);
        }

        return channels;
    }

    private static IOReportChannel WithValues(IOReportChannel channel, nint item)
    {
        switch (MacNative.IOReportChannelGetFormat(item))
        {
            case IOReportChannel.FormatSimple:
                return channel with { Integer = MacNative.IOReportSimpleGetIntegerValue(item, 0) };
            case IOReportChannel.FormatState:
                var count = MacNative.IOReportStateGetCount(item);
                var states = new List<(string, long)>();
                for (var index = 0; index < count && index < 256; index++)
                {
                    var name = CoreFoundation.ToText(MacNative.IOReportStateGetNameForIndex(item, index)) ?? $"S{index}";
                    states.Add((name, MacNative.IOReportStateGetResidency(item, index)));
                }

                return channel with { States = states };
            default:
                return channel;
        }
    }
}
