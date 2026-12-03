using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using ThixSense.Core.Infrastructure;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>The chip generation (picks the SMC key tables). Unknown = an Apple Silicon chip whose name is not known.</summary>
internal enum MacChipFamily
{
    Unknown,
    Intel,
    M1,
    M2,
    M3,
    M4,
    M5,
    M6,
}

/// <summary>The tier of an Apple Silicon chip.</summary>
internal enum MacChipTier
{
    Base,
    Pro,
    Max,
    Ultra,
}

/// <summary>What the macOS source needs to know about the machine before it chooses its readers.</summary>
/// <param name="ChipName">"Apple M2 Pro", "Intel(R) Core(TM) i7-9750H CPU @ 2.60GHz" (the real chip also under Rosetta).</param>
/// <param name="IsAppleSilicon">hw.optional.arm64 = 1 (also true for an x64 build under Rosetta): the decisions follow the hardware.</param>
/// <param name="IsTranslated">sysctl.proc_translated = 1: this x64 process runs under Rosetta on Apple Silicon.</param>
/// <param name="IsVirtualMachine">kern.hv_vmm_present = 1: a macOS VM (GitHub runners, UTM, Parallels) – no SMC, HID or IOReport sensors.</param>
/// <param name="OsVersion">"15.5" (kern.osproductversion).</param>
internal sealed record MacPlatform(string ChipName, MacChipFamily Family, MacChipTier Tier, bool IsAppleSilicon, bool IsTranslated,
    bool IsVirtualMachine, string Model, string OsVersion)
{
    /// <summary>The platform when sysctl cannot be read at all: nothing known, the readers decide by what they find.</summary>
    public static MacPlatform Unknown { get; } = new("", MacChipFamily.Unknown, MacChipTier.Base, false, false, false, "", "");

    /// <summary>The major version of macOS (15, 26, 27 …), 0 when unknown.</summary>
    public int OsMajorVersion => int.TryParse(OsVersion.Split('.')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var major) ? major : 0;

    /// <summary>Reads the platform (sysctl; under Rosetta the real chip name comes from the arm64 sysctl tool).</summary>
    [SupportedOSPlatform("macos")]
    public static MacPlatform Read()
    {
        var isAppleSilicon = Sysctl.GetInteger("hw.optional.arm64") == 1;
        var isTranslated = Sysctl.GetInteger("sysctl.proc_translated") == 1;
        var brand = (Sysctl.GetString("machdep.cpu.brand_string") ?? "").Trim();
        if (isTranslated)
        {
            brand = NativeBrandString() ?? brand;
        }

        var (family, tier) = ParseChip(brand, isAppleSilicon);
        return new MacPlatform(brand, family, tier, isAppleSilicon, isTranslated, Sysctl.GetInteger("kern.hv_vmm_present") == 1,
            Sysctl.GetString("hw.model") ?? "", Sysctl.GetString("kern.osproductversion") ?? "");
    }

    /// <summary>
    /// The chip family and tier from the brand string ("Apple M3 Max" → M3, Max). Not Apple Silicon and not matched: Intel. Apple Silicon and
    /// not matched (under Rosetta the brand string is an emulated x86 name, or a chip newer than this table): Unknown.
    /// </summary>
    public static (MacChipFamily Family, MacChipTier Tier) ParseChip(string brand, bool isAppleSilicon)
    {
        if (!isAppleSilicon && brand.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            return (MacChipFamily.Intel, MacChipTier.Base);
        }

        var match = Regex.Match(brand, @"\bM(\d+)\b(?:\s+(Pro|Max|Ultra))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return (isAppleSilicon ? MacChipFamily.Unknown : MacChipFamily.Intel, MacChipTier.Base);
        }

        var family = match.Groups[1].Value switch
        {
            "1" => MacChipFamily.M1,
            "2" => MacChipFamily.M2,
            "3" => MacChipFamily.M3,
            "4" => MacChipFamily.M4,
            "5" => MacChipFamily.M5,
            "6" => MacChipFamily.M6,
            _ => MacChipFamily.Unknown,
        };
        var tier = match.Groups[2].Value.ToLowerInvariant() switch
        {
            "pro" => MacChipTier.Pro,
            "max" => MacChipTier.Max,
            "ultra" => MacChipTier.Ultra,
            _ => MacChipTier.Base,
        };
        return (family, tier);
    }

    /// <summary>Under Rosetta: the chip name as the native (arm64) sysctl tells it, or null.</summary>
    private static string? NativeBrandString()
    {
        try
        {
            var result = ProcessRunner.Run("/usr/bin/arch", ["-arm64", "/usr/sbin/sysctl", "-n", "machdep.cpu.brand_string"], TimeSpan.FromSeconds(5));
            var brand = result.Output.Trim();
            return result.Succeeded && brand.Length > 0 ? brand : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
}
