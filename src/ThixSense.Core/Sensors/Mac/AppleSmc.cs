using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// SMCKeyData_t of smc.h (smcFanControl, SMCKit, exelban/stats, macmon use the same layout): 80 bytes, natural C alignment (no #pragma pack).
/// Offsets: key 0, vers 4 (6 bytes), pLimitData 12 (16 bytes), keyInfo 28 (dataSize 28, dataType 32, dataAttributes 36, padded to 40),
/// result 40, status 41, data8 42, data32 44, bytes 48..79. The kernel checks the size: input and output are both exactly 80 bytes.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 80)]
internal unsafe struct SmcKeyData
{
    [FieldOffset(0)] public uint Key;
    [FieldOffset(28)] public uint DataSize;
    [FieldOffset(32)] public uint DataType;
    [FieldOffset(36)] public byte DataAttributes;
    [FieldOffset(40)] public byte Result;
    [FieldOffset(41)] public byte Status;
    [FieldOffset(42)] public byte Data8;
    [FieldOffset(44)] public uint Data32;
    [FieldOffset(48)] public fixed byte Bytes[32];
}

/// <summary>One SMC reading: the key, its 4-character type and the raw bytes (DataSize of them).</summary>
internal readonly record struct SmcReading(string Key, string DataType, byte[] Bytes)
{
    public double? Number => SmcValue.TryDecode(DataType, Bytes, out var value) ? value : null;

    public string? Text => SmcValue.TryDecodeText(DataType, Bytes);
}

/// <summary>
/// Read-only access to the System Management Controller through the AppleSMC user client – no root, no entitlement. IOConnectCallStructMethod
/// selector 2 (KERNEL_INDEX_SMC); the command goes in Data8: 9 = key info (size + type), 5 = read bytes (KeyInfo.DataSize set in the input),
/// 8 = the key at an index (Data32). Result 0x84 = key not found. Writing (6) needs root and is never done: ThixSense controls no fan. The key
/// infos are cached, so a read is one call. Opened once by the source, kept open, closed by <see cref="Dispose"/>.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class AppleSmc : IDisposable
{
    private const uint KernelIndexSmc = 2;
    private const byte CommandReadBytes = 5;
    private const byte CommandReadIndex = 8;
    private const byte CommandReadKeyInfo = 9;

    private readonly Dictionary<uint, (uint Size, uint Type)> _keyInfos = [];
    private uint _connection;

    private AppleSmc(uint connection) => _connection = connection;

    /// <summary>
    /// Opens the SMC, or null (a VM under Apple Virtualization has no AppleSMC; one under another hypervisor may have a virtual SMC with a few
    /// constant keys). On Apple Silicon several services match "AppleSMC": the one named "AppleSMCKeysEndpoint" holds the keys; on Intel the
    /// service is named "AppleSMC". Every match is tried: the endpoint wins, else the first one whose "#KEY" can be read.
    /// </summary>
    public static AppleSmc? TryOpen()
    {
        AppleSmc? chosen = null;
        var chosenIsEndpoint = false;
        var task = MacNative.mach_task_self();
        IORegistry.ForEachService("AppleSMC", entry =>
        {
            var isEndpoint = IORegistry.Name(entry) == "AppleSMCKeysEndpoint";
            if (chosenIsEndpoint || (chosen is not null && !isEndpoint))
            {
                return;
            }

            uint connection;
            if (MacNative.IOServiceOpen(entry, task, 0, &connection) != MacNative.Success || connection == 0)
            {
                return;
            }

            var candidate = new AppleSmc(connection);
            if (candidate.KeyCount() <= 0)
            {
                candidate.Dispose();
                return;
            }

            chosen?.Dispose();
            chosen = candidate;
            chosenIsEndpoint = isEndpoint;
        });

        return chosen;
    }

    /// <summary>The number of keys ("#KEY", ui32), 0 when unreadable. Apple Silicon has about 1,500–3,000 keys, Intel 300–900.</summary>
    public int KeyCount() => Read("#KEY")?.Number is { } count and > 0 and < 100_000 ? (int)count : 0;

    /// <summary>The key at <paramref name="index"/> (0 ≤ index &lt; KeyCount), or null.</summary>
    public string? KeyAt(int index)
    {
        var input = new SmcKeyData { Data8 = CommandReadIndex, Data32 = (uint)index };
        return Call(ref input, out var output) && output.Result == 0 ? SmcValue.FromFourCc(output.Key) : null;
    }

    /// <summary>Every key (one call per key, about 10–50 µs each): once per source, never per tick – the keys do not change while running.</summary>
    public List<string> AllKeys()
    {
        var count = KeyCount();
        var keys = new List<string>(count);
        for (var index = 0; index < count; index++)
        {
            if (KeyAt(index) is { } key)
            {
                keys.Add(key);
            }
        }

        return keys;
    }

    /// <summary>Reads a key, or null when it does not exist or cannot be read.</summary>
    public SmcReading? Read(string key)
    {
        if (key.Length != 4)
        {
            return null;
        }

        var fourCc = SmcValue.ToFourCc(key);
        if (!TryKeyInfo(fourCc, out var info) || info.Size == 0 || info.Size > 32)
        {
            return null;
        }

        var input = new SmcKeyData { Key = fourCc, DataSize = info.Size, Data8 = CommandReadBytes };
        if (!Call(ref input, out var output) || output.Result != 0)
        {
            _keyInfos.Remove(fourCc);
            return null;
        }

        var bytes = new byte[info.Size];
        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] = output.Bytes[index];
        }

        return new SmcReading(key, SmcValue.FromFourCc(info.Type), bytes);
    }

    /// <summary>A numeric key decoded (°C, RPM, W, V, A …), or null.</summary>
    public double? ReadNumber(string key) => Read(key)?.Number;

    public void Dispose()
    {
        if (_connection == 0)
        {
            return;
        }

        MacNative.IOServiceClose(_connection);
        _connection = 0;
    }

    private bool TryKeyInfo(uint fourCc, out (uint Size, uint Type) info)
    {
        if (_keyInfos.TryGetValue(fourCc, out info))
        {
            return true;
        }

        var input = new SmcKeyData { Key = fourCc, Data8 = CommandReadKeyInfo };
        if (!Call(ref input, out var output) || output.Result != 0)
        {
            return false;
        }

        info = (output.DataSize, output.DataType);
        if (info.Size > 0 && info.Type != 0)
        {
            _keyInfos[fourCc] = info;
        }

        return true;
    }

    private bool Call(ref SmcKeyData input, out SmcKeyData output)
    {
        output = default;
        if (_connection == 0)
        {
            return false;
        }

        var outputSize = (nuint)sizeof(SmcKeyData);
        fixed (SmcKeyData* inputPointer = &input)
        fixed (SmcKeyData* outputPointer = &output)
        {
            return MacNative.IOConnectCallStructMethod(_connection, KernelIndexSmc, inputPointer, (nuint)sizeof(SmcKeyData), outputPointer,
                &outputSize) == MacNative.Success;
        }
    }
}
