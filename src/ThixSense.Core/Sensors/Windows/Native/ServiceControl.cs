using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ThixSense.Core.Sensors.Windows.Native;

/// <summary>Where a Windows service stands.</summary>
internal enum ServiceRunState
{
    NotInstalled,
    Stopped,
    Starting,
    Stopping,
    Running,
    Unknown,
}

/// <summary>The state of a service and the id of its process (0 when it does not run).</summary>
internal readonly record struct ServiceQuery(ServiceRunState State, int ProcessId)
{
    public static ServiceQuery NotInstalled { get; } = new(ServiceRunState.NotInstalled, 0);
}

/// <summary>
/// Asks the service control manager how a service stands – read only (SC_MANAGER_CONNECT, SERVICE_QUERY_STATUS), works without rights. The
/// process id is what the pipe client checks: it trusts the pipe only when its server is the process of the service.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ServiceControl
{
    private const uint ManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int ServiceDoesNotExist = 1060;

    public static ServiceQuery Query(string serviceName)
    {
        var manager = WindowsNative.OpenSCManager(null, null, ManagerConnect);
        if (manager == 0)
        {
            return new ServiceQuery(ServiceRunState.Unknown, 0);
        }

        try
        {
            var service = WindowsNative.OpenService(manager, serviceName, ServiceQueryStatus);
            if (service == 0)
            {
                return Marshal.GetLastPInvokeError() == ServiceDoesNotExist ? ServiceQuery.NotInstalled : new ServiceQuery(ServiceRunState.Unknown, 0);
            }

            try
            {
                return WindowsNative.QueryServiceStatus(service) is { } status ? Parse(status) : new ServiceQuery(ServiceRunState.Unknown, 0);
            }
            finally
            {
                WindowsNative.CloseServiceHandle(service);
            }
        }
        finally
        {
            WindowsNative.CloseServiceHandle(manager);
        }
    }

    /// <summary>SERVICE_STATUS_PROCESS: dwCurrentState @4 (1 stopped, 2 start pending, 3 stop pending, 4 running …), dwProcessId @28.</summary>
    public static ServiceQuery Parse(ReadOnlySpan<byte> status)
    {
        var state = BinaryPrimitives.ReadInt32LittleEndian(status[4..]) switch
        {
            1 or 7 => ServiceRunState.Stopped,
            2 or 5 => ServiceRunState.Starting,
            3 or 6 => ServiceRunState.Stopping,
            4 => ServiceRunState.Running,
            _ => ServiceRunState.Unknown,
        };
        return new ServiceQuery(state, BinaryPrimitives.ReadInt32LittleEndian(status[28..]));
    }
}
