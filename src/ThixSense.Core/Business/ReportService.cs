using System.Text;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>
/// Writes the text reports of the UI into files the person chose ("Bericht speichern …" on the page System) and hands out the folder of ThixSense's
/// own diagnostic log ("Log-Ordner öffnen") – the UI touches no file itself.
/// </summary>
public static class ReportService
{
    /// <summary>
    /// The folder of ThixSense's diagnostic log (<see cref="AppPaths.LogDirectory"/>), made when it is not there yet ("Log-Ordner öffnen" in the
    /// settings, the tray and the problem report); a <see cref="BusinessException"/> when it cannot be made.
    /// </summary>
    public static string EnsureDiagnosticFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            return AppPaths.LogDirectory;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException(F("Der Log-Ordner lässt sich nicht anlegen: {0}", "The log folder cannot be created: {0}", exception.Message));
        }
    }

    /// <summary>
    /// Writes the system report (<see cref="SystemInfoService.Report"/>) as UTF-8 text with BOM to <paramref name="targetPath"/> (a full path; field
    /// "ReportPath").
    /// </summary>
    public static void SaveSystemReport(SystemSummary summary, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || !Path.IsPathFullyQualified(targetPath))
        {
            throw new BusinessException(T("Bitte einen vollständigen Dateipfad angeben.", "Please enter a full file path."), "ReportPath");
        }

        try
        {
            File.WriteAllText(targetPath, SystemInfoService.Report(summary), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BusinessException(F("Der Bericht konnte nicht gespeichert werden: {0}", "The report could not be saved: {0}", exception.Message), "ReportPath");
        }
    }
}
