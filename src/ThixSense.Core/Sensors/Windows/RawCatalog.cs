namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// A piece of hardware as LibreHardwareMonitor names it: its identifier ("/amdcpu/0"), its name, its <c>HardwareType</c> as text ("Cpu",
/// "GpuNvidia", "SuperIO" …) and the identifier of its parent (a SuperIO chip sits on "/motherboard"). The same shape comes from LHM in this
/// process, from the sensor service over the pipe and from ThixSense's own readers (drives without rights), so all of them map alike.
/// </summary>
internal sealed record RawHardware(string Key, string Name, string Type, string? ParentKey = null);

/// <summary>A sensor as LibreHardwareMonitor names it: its identifier ("/amdcpu/0/temperature/2"), hardware, name, <c>SensorType</c> as text, index.</summary>
internal sealed record RawSensor(string Key, string HardwareKey, string Name, string Type, int Index);

/// <summary>What a Windows reader found; <see cref="Version"/> grows when it discovered again.</summary>
internal sealed record RawCatalog(IReadOnlyList<RawHardware> Hardware, IReadOnlyList<RawSensor> Sensors, long Version)
{
    public static RawCatalog Empty { get; } = new([], [], 0);

    /// <summary>
    /// The catalog of this process with the sensor service's on top: the service's hardware and sensors replace those of the same key (the CPU
    /// exists in both with the same identifiers – the service reads it with rights), everything only one of them has is kept.
    /// </summary>
    public static RawCatalog Merge(RawCatalog local, RawCatalog? service, long version)
    {
        if (service is null || (service.Hardware.Count == 0 && service.Sensors.Count == 0))
        {
            return local with { Version = version };
        }

        var hardware = new List<RawHardware>();
        var serviceHardware = service.Hardware.ToDictionary(item => item.Key);
        foreach (var item in local.Hardware)
        {
            hardware.Add(serviceHardware.Remove(item.Key, out var replacement) ? replacement : item);
        }

        hardware.AddRange(service.Hardware.Where(item => serviceHardware.ContainsKey(item.Key)));

        var serviceKeys = service.Sensors.Select(sensor => sensor.Key).ToHashSet();
        var sensors = local.Sensors.Where(sensor => !serviceKeys.Contains(sensor.Key)).Concat(service.Sensors).ToList();
        return new RawCatalog(hardware, sensors, version);
    }
}

/// <summary>
/// What the mapping needs to know about this computer: the drive Windows runs from and the adapter of the default route (for the roles), and the
/// logical processors by their number (for the names of the per-thread loads; null when unknown).
/// </summary>
internal sealed record RoleContext(int? SystemDriveNumber = null, Guid? PrimaryNetworkAdapter = null,
    IReadOnlyDictionary<int, LogicalProcessor>? Processors = null)
{
    public static RoleContext None { get; } = new();
}

/// <summary>A logical processor: its core (1-based, in Windows' order of the cores), its thread on that core (1-based) and how many threads that core has.</summary>
internal sealed record LogicalProcessor(int Core, int Thread, int ThreadsOfCore);
