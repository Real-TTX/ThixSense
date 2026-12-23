namespace ThixSense.Core.SystemInfo;

/// <summary>
/// The makers of memory modules by their JEDEC number (JEP106: the count of continuation codes – the bank less one – and the code), as macOS
/// ("0x029E") and the SMBIOS table (02 9E) write it. Bit 7 of the count is parity and does not matter.
/// </summary>
internal static class MemoryVendors
{
    /// <summary>The maker, or null for a number not known here (0 = the firmware does not say).</summary>
    public static string? Name(int continuations, int code) => (continuations & 0x7F, code) switch
    {
        (0, 0x2C) => "Micron",
        (0, 0xAD) => "SK hynix",
        (0, 0xCE) => "Samsung",
        (1, 0x98) => "Kingston",
        (2, 0x9E) => "Corsair",
        (2, 0xFE) => "Elpida",
        (3, 0x0B) => "Nanya",
        (4, 0xCB) => "ADATA",
        (4, 0xCD) => "G.Skill",
        (4, 0xEF) => "Team Group",
        (5, 0x9B) => "Crucial",
        _ => null,
    };
}
