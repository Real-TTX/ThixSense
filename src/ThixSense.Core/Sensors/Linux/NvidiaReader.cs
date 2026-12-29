using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace ThixSense.Core.Sensors.Linux;

/// <summary>The cards of NVIDIA: their own nvidia-smi writes a line for each every two seconds, as long as ThixSense runs.</summary>
internal sealed class NvidiaReader : IDisposable
{
    private const string Fields = "index,name,utilization.gpu,temperature.gpu,power.draw,clocks.gr,memory.used,memory.total,fan.speed";
    private readonly Process _process;
    private readonly Dictionary<string, double[]> _values = [];
    private readonly ManualResetEventSlim _isRead = new();

    private NvidiaReader(Process process)
    {
        _process = process;
        process.OutputDataReceived += (_, line) => Take(line.Data);
        process.BeginOutputReadLine();
        _isRead.Wait(TimeSpan.FromSeconds(3));
    }

    public List<(string Key, string Name)> Cards { get; } = [];

    /// <summary>Null without the driver of NVIDIA.</summary>
    public static NvidiaReader? Start()
    {
        try
        {
            return Process.Start(new ProcessStartInfo("nvidia-smi", ["--query-gpu=" + Fields, "--format=csv,noheader,nounits", "-l", "2"]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }) is { } process
                ? new NvidiaReader(process) : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    public void Fill(IDictionary<string, double> values)
    {
        lock (_values)
        {
            foreach (var (key, card) in _values)
            {
                Put("load", card[0]);
                Put("temperature", card[1]);
                Put("power", card[2]);
                Put("clock", card[3]);
                Put("memory", card[5] > 0 ? 100 * card[4] / card[5] : double.NaN);
                Put("fan", card[6]);

                void Put(string name, double value)
                {
                    if (double.IsFinite(value))
                    {
                        values[$"{key}/{name}"] = value;
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _process.Kill();
        }
        catch (InvalidOperationException)
        {
            // it ended by itself
        }

        _process.Dispose();
        _isRead.Dispose();
    }

    private void Take(string? line)
    {
        var parts = line?.Split(',', StringSplitOptions.TrimEntries) ?? [];
        if (parts.Length != 9 || !int.TryParse(parts[0], out _))
        {
            return;
        }

        lock (_values)
        {
            var key = $"gpu/nvidia{parts[0]}";
            if (_values.TryAdd(key, []) && !_isRead.IsSet)
            {
                Cards.Add((key, parts[1]));
            }

            // "[N/A]": this card does not tell
            _values[key] = [.. parts[2..].Select(part => double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN)];
            _isRead.Set();
        }
    }
}
