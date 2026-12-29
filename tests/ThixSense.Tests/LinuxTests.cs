using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Linux;

namespace ThixSense.Tests;

/// <summary>The sensors of Linux, read from a folder that stands for "/".</summary>
public sealed class LinuxTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thixsense-linux-" + Guid.NewGuid().ToString("N"));

    public LinuxTests()
    {
        Put("proc/stat", "cpu 100 0 100 800 0 0 0 0 0 0\ncpu0 100 0 100 800 0 0 0 0 0 0\nintr 1\n");
        Put("proc/meminfo", "MemTotal:       16777216 kB\nMemAvailable:    4194304 kB\nSwapTotal: 0 kB\nSwapFree: 0 kB\n");
        Put("proc/cpuinfo", "processor : 0\nmodel name : AMD Ryzen 7\n");
        Put("proc/diskstats", " 259 0 nvme0n1 10 0 2000 5 10 0 4000 5 0 1000 10 0 0\n");
        Put("sys/class/hwmon/hwmon0/name", "k10temp\n");
        Put("sys/class/hwmon/hwmon0/temp1_input", "45500\n");
        Put("sys/class/hwmon/hwmon0/temp1_label", "Tctl\n");
        Put("sys/class/hwmon/hwmon0/temp1_max", "95000\n");
        Put("sys/class/hwmon/hwmon1/name", "nct6798\n");
        Put("sys/class/hwmon/hwmon2/name", "nvme\n");
        Put("sys/class/hwmon/hwmon2/temp1_input", "-273150\n"); // a virtual drive
        Put("sys/class/hwmon/hwmon1/fan2_input", "1234\n");
        Put("sys/class/hwmon/hwmon1/in0_input", "1056\n");
        Put("sys/block/nvme0n1/size", "2000000\n");
        Put("sys/block/nvme0n1/device/model", "Samsung SSD 990 PRO\n");
        Put("sys/block/loop0/size", "100\n");
        Put("sys/class/net/eth0/device/vendor", "0x8086\n");
        Put("sys/class/net/eth0/statistics/rx_bytes", "1000\n");
        Put("sys/class/net/eth0/statistics/tx_bytes", "500\n");
        Put("sys/class/net/docker0/statistics/rx_bytes", "1\n");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void The_files_of_the_kernel_become_sensors_with_values()
    {
        using var source = new LinuxSensors(_root);
        var catalog = source.Discover();
        Assert.Contains(catalog.Hardware, hardware => hardware.Name == "AMD Ryzen 7");
        Assert.Contains(catalog.Hardware, hardware => hardware.Name == "Samsung SSD 990 PRO");
        Assert.DoesNotContain(catalog.Hardware, hardware => hardware.Key.Contains("loop") || hardware.Key.Contains("docker"));
        Assert.DoesNotContain(catalog.Sensors, sensor => sensor.Key.EndsWith("_max", StringComparison.Ordinal)); // a limit is no value
        Assert.DoesNotContain(catalog.Sensors, sensor => sensor.Key.Contains("nvme/temp"));
        Assert.Equal(SensorRole.CpuTemperature, catalog.Sensors.Single(sensor => sensor.Name == "Tctl").Role);
        Assert.All(catalog.Sensors.Where(sensor => sensor.Role != SensorRole.None).GroupBy(sensor => sensor.Role), role => Assert.Single(role));
        Assert.Equal(catalog.Sensors.Count, catalog.Sensors.Select(sensor => sensor.Key).Distinct().Count());
        Assert.All(catalog.Sensors, sensor => Assert.Contains(catalog.Hardware, hardware => hardware.Key == sensor.HardwareKey));

        var values = new Dictionary<string, double>();
        Assert.True(source.Poll(values));
        Assert.Equal(45.5, values["hwmon/k10temp/temp1_input"], 3);
        Assert.Equal(1234, values["hwmon/nct6798/fan2_input"], 3);
        Assert.Equal(1.056, values["hwmon/nct6798/in0_input"], 3);
        Assert.Equal(75, values["memory/load"], 3);
        Assert.Equal(12, values["memory/used"], 3);
    }

    [Fact]
    public void Load_and_throughput_come_from_what_grew()
    {
        using var source = new LinuxSensors(_root);
        source.Discover();
        var values = new Dictionary<string, double>();
        source.Poll(values);
        Assert.DoesNotContain("net/eth0/down", values.Keys);

        Put("proc/stat", "cpu 150 0 100 850 0 0 0 0 0 0\ncpu0 150 0 100 850 0 0 0 0 0 0\nintr 1\n");
        Put("sys/class/net/eth0/statistics/rx_bytes", "101000\n");
        Thread.Sleep(100);
        source.Poll(values);
        Assert.Equal(50, values["cpu/load"], 3);
        Assert.InRange(values["net/eth0/down"], 1, 1_000_001);
        Assert.Equal(0, values["net/eth0/up"]);
    }

    [Fact]
    public void A_new_device_asks_for_a_new_catalog()
    {
        using var source = new LinuxSensors(_root);
        source.Discover();
        Assert.True(source.Poll(new Dictionary<string, double>()));
        Put("sys/block/sda/size", "5\n");
        Assert.False(source.Poll(new Dictionary<string, double>()));
    }

    private void Put(string file, string text)
    {
        var path = Path.Combine(_root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
