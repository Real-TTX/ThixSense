using System.Runtime.Versioning;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;

namespace ThixSense.Core.Sensors.Windows;

/// <summary>
/// The entry to the sensors of Windows (compiles everywhere; LibreHardwareMonitor and the service host exist only in the Windows build):
/// <see cref="Create"/> = the sensor service when it answers, else LibreHardwareMonitor in this process plus what Windows gives without rights
/// (<see cref="WindowsSensorSource"/>); <see cref="RunService"/> = "ThixSense.exe --sensor-service [--console]".
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsSensors
{
    /// <summary>"--sensor-service --console": the service's host as a normal process of the current user (development).</summary>
    public const string ConsoleArgument = "--console";

    private static int _serviceCheckRequested;

    /// <summary>
    /// The source for the hub. Tests never touch real sensors: inside a test host this is <see cref="NullSensorSource"/>. Nothing is opened here –
    /// LibreHardwareMonitor opens at the first discovery, on the hub's thread.
    /// </summary>
    public static ISensorSource Create() => IsTestHost ? new NullSensorSource() : CreatePlatformSource();

    /// <summary>After installing or updating the sensor service: the running source looks for it at its next poll (not only every 30 s).</summary>
    public static void CheckServiceSoon() => Interlocked.Exchange(ref _serviceCheckRequested, 1);

    /// <summary>
    /// The platform source without the test guard. <paramref name="trustedServiceProcessId"/>: trust the pipe of this process instead of the
    /// installed service's (the console host of a developer, "--sensors-report … --service-pid &lt;id&gt;").
    /// </summary>
    internal static ISensorSource CreatePlatformSource(int? trustedServiceProcessId = null)
    {
#if WINDOWS
        Lhm.LhmSensorSource? local = null;
        return new WindowsSensorSource(
            () => local = new Lhm.LhmSensorSource(),
            () => ServiceSensorSource.Connect(trustedProcessId: trustedServiceProcessId),
            () => local?.FrequentKeys ?? new HashSet<string>(),
            WindowsRoleContext.Read);
#else
        return new NullSensorSource();
#endif
    }

    internal static bool TakeServiceCheckRequest() => Interlocked.Exchange(ref _serviceCheckRequested, 0) == 1;

    /// <summary>
    /// "ThixSense.exe --sensor-service": the sensor service under the service control manager (LocalSystem); with "--console" the same host as a
    /// normal process until Enter or Ctrl+C. The service logs into its own folder (admin-only, %ProgramFiles%\ThixSense\Sensordienst\logs).
    /// Exit code 0, or 2 when this build has no service.
    /// </summary>
    public static int RunService(IReadOnlyList<string> args)
    {
        var console = args.Contains(ConsoleArgument);
        if (!console)
        {
            // before anything reads the data folder: SYSTEM writes only into the admin-only service folder
            Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, SensorServiceManager.ServiceFolder);
        }

        ProblemReports.Install(showMessageBox: false);
#if WINDOWS
        if (!console)
        {
            System.ServiceProcess.ServiceBase.Run(new Lhm.SensorWindowsService());
            return 0;
        }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stop.Cancel();
        };
        var host = Task.Run(() => Lhm.SensorServiceHost.RunAsync(console: true, stop.Token));
        Console.WriteLine($"ThixSense-Sensordienst (Konsole, Prozess {Environment.ProcessId}) – Pipe {SensorServiceManager.PipeName}. Ende mit Enter oder Strg+C.");
        _ = Task.Run(() =>
        {
            try
            {
                // no input at all (started without a console): only Ctrl+C or ending the process stops it
                if (Console.ReadLine() is null)
                {
                    return;
                }
            }
            catch (IOException)
            {
                return;
            }

            stop.Cancel();
        });
        host.GetAwaiter().GetResult();
        return 0;
#else
        return 2;
#endif
    }

    /// <summary>Whether this process is a test host (xUnit): then no real sensor is ever opened.</summary>
    internal static bool IsTestHost { get; } = AppDomain.CurrentDomain.GetAssemblies()
        .Any(assembly => assembly.GetName().Name is "xunit.core" or "xunit.v3.core" or "testhost");
}
