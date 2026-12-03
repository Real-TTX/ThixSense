using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Mac;

/// <summary>
/// Every native function the macOS source calls: CoreFoundation, IOKit (public, plus the private IOHIDEventSystemClient functions IOKit
/// exports), libIOReport (private) and libSystem (sysctl, Mach). Only blittable types: pointers are <c>nint</c>, <c>io_object_t</c> and
/// <c>mach_port_t</c> are <c>uint</c>, <c>CFIndex</c> is <c>nint</c>, <c>size_t</c> is <c>nuint</c>, <c>Boolean</c> is <c>byte</c>; strings going
/// in are UTF-8. Ownership: what a Create or Copy function returns must be released (<c>CFRelease</c>, <c>IOObjectRelease</c> for an
/// io_object_t); what a Get function returns is borrowed. The libraries live in the dyld shared cache: <c>File.Exists</c> is false for them
/// while dlopen works – never guard with File.Exists. The private functions are checked with <see cref="HasExport"/> before the first call.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class MacNative
{
    public const string CoreFoundationLibrary = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    public const string IOKitLibrary = "/System/Library/Frameworks/IOKit.framework/IOKit";
    public const string IOReportLibrary = "/usr/lib/libIOReport.dylib";
    public const string SystemLibrary = "/usr/lib/libSystem.B.dylib";

    /// <summary>KERN_SUCCESS / kIOReturnSuccess.</summary>
    public const int Success = 0;

    /// <summary>kIOMainPortDefault (MACH_PORT_NULL).</summary>
    public const uint MainPortDefault = 0;

    public const uint RegistryIterateRecursively = 1;
    public const uint RegistryIterateParents = 2;

    public const uint StringEncodingUtf8 = 0x08000100;
    public const nint NumberSInt32Type = 3;
    public const nint NumberSInt64Type = 4;
    public const nint NumberDoubleType = 13;

    // ---- CoreFoundation ---------------------------------------------------------------------------------------------------

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern void CFRelease(nint obj);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nuint CFGetTypeID(nint obj);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nuint CFStringGetTypeID();

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nuint CFNumberGetTypeID();

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nuint CFBooleanGetTypeID();

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nuint CFDictionaryGetTypeID();

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nuint CFArrayGetTypeID();

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nuint CFDataGetTypeID();

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFStringGetLength(nint text);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern byte CFStringGetCString(nint text, byte* buffer, nint bufferSize, uint encoding);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFNumberCreate(nint allocator, nint numberType, void* value);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern byte CFNumberGetValue(nint number, nint numberType, void* value);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern byte CFNumberIsFloatType(nint number);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern byte CFBooleanGetValue(nint boolean);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keyCallBacks, nint valueCallBacks);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFDictionaryCreateMutableCopy(nint allocator, nint capacity, nint dictionary);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern void CFDictionarySetValue(nint dictionary, nint key, nint value);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFDictionaryGetValue(nint dictionary, nint key);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFDictionaryGetCount(nint dictionary);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern void CFDictionaryGetKeysAndValues(nint dictionary, nint* keys, nint* values);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFArrayGetCount(nint array);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFArrayGetValueAtIndex(nint array, nint index);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern nint CFDataGetLength(nint data);

    [DllImport(CoreFoundationLibrary, ExactSpelling = true)]
    public static extern byte* CFDataGetBytePtr(nint data);

    // ---- IOKit (public) ---------------------------------------------------------------------------------------------------

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern nint IOServiceMatching([MarshalAs(UnmanagedType.LPUTF8Str)] string className);

    /// <summary>Consumes one reference of <paramref name="matching"/>: do not release it afterwards.</summary>
    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern uint IOServiceGetMatchingService(uint mainPort, nint matching);

    /// <summary>Consumes one reference of <paramref name="matching"/>: do not release it afterwards.</summary>
    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern int IOServiceGetMatchingServices(uint mainPort, nint matching, uint* iterator);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern uint IOIteratorNext(uint iterator);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern int IOObjectRelease(uint obj);

    /// <param name="className">io_name_t: a buffer of 128 bytes.</param>
    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern int IOObjectGetClass(uint obj, byte* className);

    /// <param name="name">io_name_t: a buffer of 128 bytes.</param>
    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern int IORegistryEntryGetName(uint entry, byte* name);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern int IORegistryEntryCreateCFProperties(uint entry, nint* properties, nint allocator, uint options);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern nint IORegistryEntryCreateCFProperty(uint entry, nint key, nint allocator, uint options);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern nint IORegistryEntrySearchCFProperty(uint entry, [MarshalAs(UnmanagedType.LPUTF8Str)] string plane, nint key, nint allocator,
        uint options);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern int IOServiceOpen(uint service, uint owningTask, uint type, uint* connection);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern int IOServiceClose(uint connection);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern int IOConnectCallStructMethod(uint connection, uint selector, void* input, nuint inputSize, void* output, nuint* outputSize);

    // ---- IOKit (private: IOHIDEventSystemClient) --------------------------------------------------------------------------

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern nint IOHIDEventSystemClientCreate(nint allocator);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern int IOHIDEventSystemClientSetMatching(nint client, nint matching);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern nint IOHIDEventSystemClientCopyServices(nint client);

    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern nint IOHIDServiceClientCopyProperty(nint service, nint key);

    /// <summary>(service, int64 event type, IOHIDEventRef matching = 0, IOOptionBits options = 0).</summary>
    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern nint IOHIDServiceClientCopyEvent(nint service, long eventType, nint matching, uint options);

    /// <summary>IOHIDFloat is a double on 64-bit; the field is <c>type &lt;&lt; 16</c> (IOHIDEventFieldBase).</summary>
    [DllImport(IOKitLibrary, ExactSpelling = true)]
    public static extern double IOHIDEventGetFloatValue(nint hidEvent, uint field);

    // ---- libIOReport (private) --------------------------------------------------------------------------------------------

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern nint IOReportCopyChannelsInGroup(nint group, nint subGroup, ulong a, ulong b, ulong c);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern void IOReportMergeChannels(nint target, nint source, nint unused);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern nint IOReportCreateSubscription(nint unused, nint desiredChannels, nint* subscribedChannels, ulong channelId, nint options);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern nint IOReportCreateSamples(nint subscription, nint subscribedChannels, nint options);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern nint IOReportCreateSamplesDelta(nint previous, nint current, nint options);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern nint IOReportChannelGetGroup(nint channel);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern nint IOReportChannelGetSubGroup(nint channel);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern nint IOReportChannelGetChannelName(nint channel);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern nint IOReportChannelGetUnitLabel(nint channel);

    /// <summary>1 = simple (one integer), 2 = state (residencies), 3 = histogram, 4 = simple array. A uint8 (read as a byte either way).</summary>
    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern byte IOReportChannelGetFormat(nint channel);

    /// <summary>The second argument is an int* out-parameter in some headers, an index in others: always 0.</summary>
    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern long IOReportSimpleGetIntegerValue(nint channel, nint zero);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern int IOReportStateGetCount(nint channel);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern nint IOReportStateGetNameForIndex(nint channel, int index);

    [DllImport(IOReportLibrary, ExactSpelling = true)]
    public static extern long IOReportStateGetResidency(nint channel, int index);

    // ---- libSystem (sysctl, Mach) -----------------------------------------------------------------------------------------

    [DllImport(SystemLibrary, ExactSpelling = true)]
    public static extern int sysctlbyname([MarshalAs(UnmanagedType.LPUTF8Str)] string name, void* oldValue, nuint* oldLength, void* newValue,
        nuint newLength);

    [DllImport(SystemLibrary, ExactSpelling = true)]
    public static extern int sysctl(int* name, uint nameLength, void* oldValue, nuint* oldLength, void* newValue, nuint newLength);

    /// <summary>The legacy function export of libsyscall (mach_legacy.c); no new port right. <see cref="TaskSelf"/> prefers the global.</summary>
    [DllImport(SystemLibrary, ExactSpelling = true)]
    public static extern uint mach_task_self();

    /// <summary>Returns a NEW send right on every call: called once and kept (<see cref="MachCounters"/>).</summary>
    [DllImport(SystemLibrary, ExactSpelling = true)]
    public static extern uint mach_host_self();

    [DllImport(SystemLibrary, ExactSpelling = true)]
    public static extern int host_processor_info(uint host, int flavor, uint* processorCount, int** processorInfo, uint* processorInfoCount);

    [DllImport(SystemLibrary, ExactSpelling = true)]
    public static extern int host_statistics64(uint host, int flavor, int* info, uint* count);

    [DllImport(SystemLibrary, ExactSpelling = true)]
    public static extern int host_page_size(uint host, nuint* pageSize);

    [DllImport(SystemLibrary, ExactSpelling = true)]
    public static extern int vm_deallocate(uint task, nuint address, nuint size);

    /// <summary>CLOCK_MONOTONIC_RAW of macOS (clockid_t 4): monotonic and it keeps counting while the Mac sleeps.</summary>
    public const int ClockMonotonicRaw = 4;

    /// <summary>The time of <paramref name="clockId"/> in nanoseconds (macOS 10.12+), 0 on an error.</summary>
    [DllImport(SystemLibrary, ExactSpelling = true)]
    public static extern ulong clock_gettime_nsec_np(int clockId);

    /// <summary>
    /// The task port of this process: the global <c>mach_task_self_</c> the header macro reads (set by libSystem at start), else the legacy function.
    /// Neither makes a new port right.
    /// </summary>
    public static uint TaskSelf()
    {
        var global = DataExport(SystemLibrary, "mach_task_self_");
        return global != 0 && *(uint*)global is var port and not 0 ? port : mach_task_self();
    }

    // ---- availability -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether <paramref name="library"/> exports <paramref name="symbol"/>. The private functions are checked with this before their first call
    /// (a missing one would throw EntryPointNotFoundException at the call); a VM, Rosetta or a future macOS may lack them.
    /// </summary>
    public static bool HasExport(string library, string symbol) =>
        NativeLibrary.TryLoad(library, out var handle) && NativeLibrary.TryGetExport(handle, symbol, out _);

    /// <summary>The address of an exported data symbol (kCFTypeDictionaryKeyCallBacks …), or 0.</summary>
    public static nint DataExport(string library, string symbol)
    {
        if (!NativeLibrary.TryLoad(library, out var handle))
        {
            return 0;
        }

        return NativeLibrary.TryGetExport(handle, symbol, out var address) ? address : 0;
    }
}
