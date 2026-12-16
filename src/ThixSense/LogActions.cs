using ThixSense.Core.Business;
using ThixSense.Core.Models;

namespace ThixSense;

/// <summary>
/// Starting and stopping a log from the UI – the sensors page, the card of the running log, the small start form and the tray: the file work
/// (making the folder and the CSV; at the end reading, packing and saving it – seconds for a log of hours) runs off the UI thread, the caller gets
/// the result back on the UI thread. Errors are <see cref="BusinessException"/>s with a German message.
/// </summary>
internal static class LogActions
{
    /// <summary>
    /// Starts a log (<see cref="LogService.Start"/>). A log folder that cannot be made or written (a USB drive or a NAS that is not there, no rights)
    /// is a <see cref="BusinessException"/> at the field "LogFolder", never the system's English message alone.
    /// </summary>
    public static async Task<LogSession> StartAsync(LogOptions? options = null)
    {
        try
        {
            return await Task.Run(() => LogService.Start(options));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException(F("Der Protokollordner {0} ist nicht beschreibbar: {1}", "The log folder {0} is not writable: {1}", SettingsService.SensorLogFolder(), exception.Message), "LogFolder");
        }
    }

    /// <summary>Stops the running log (<see cref="LogService.Stop"/>: its statistics, its packed samples); null when none ran.</summary>
    public static Task<LogSession?> StopAsync() => Task.Run(LogService.Stop);
}
