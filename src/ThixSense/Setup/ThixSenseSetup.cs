using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Setup;

/// <summary>
/// The Windows setup of ThixSense in MatDesktop's setup window (SETUP-01, SETUP-02): one window for install, update and
/// uninstall, 600 × 560, the footer with "Version x · channel" (SETUP-07). Install: Welcome (per user, no administrator
/// rights, where to: SETUP-03) → Options → Progress → Finish. Update: Welcome with the installed and the new version →
/// Progress → Finish. Uninstall: what goes – with the sensor service and ThixSense's PawnIO when they are there (one UAC prompt while it runs) –
/// and "Auch meine Daten auf diesem Computer löschen" (off) → Progress → Finish (SETUP-04). The work
/// (InstallService, business layer) runs on a background task and reports its steps; the window only steers and cannot be
/// closed halfway through.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ThixSenseSetup
{
    /// <summary>Shows the assistant; <paramref name="finished"/> gets true when the program folder has to be removed after this process ended.</summary>
    public static void Run(bool isUninstall, Action<bool> finished)
    {
        var removeProgramFolder = false;
        var isUpdate = !isUninstall && InstallService.IsInstalled;
        var source = App.ExecutablePath;
        // the service serves every account and runs as SYSTEM: the text says that it goes too (its state takes up to 0.3 s when it runs)
        var removesSensorService = isUninstall && SensorServiceManager.GetStatus() is { IsInstalled: true } or { IsDriverRemovable: true };
        MatSetupWindow? window = null;
        window = Create(isUninstall, isUpdate, InstallService.InstalledVersion, InstallService.ProgramFolder, async run =>
        {
            void Report(string step) => run.Progress.Report(new MatSetupReport(step, MatSetupStepState.Done));
            try
            {
                if (isUninstall)
                {
                    removeProgramFolder = await Task.Run(() => InstallService.Uninstall(run.DeleteData, Report));
                    window!.Steps[^1].Text = UninstalledText(run.DeleteData);
                }
                else
                {
                    var choices = isUpdate ? null : Choices(run.Options);
                    await Task.Run(() => InstallService.Install(source, choices, Report));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                                  or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
            {
                Log.Error(isUninstall ? "Uninstall failed" : "Setup failed", exception);
                throw new InvalidOperationException(F("{0}\n\nDetails stehen im Protokoll ({1}).", "{0}\n\nDetails are in the log ({1}).", exception.Message, AppPaths.LogDirectory), exception);
            }
        }, removesSensorService);

        window.Finished += (_, _) =>
        {
            if (window.StartNow)
            {
                InstallService.StartInstalled();
            }

            finished(removeProgramFolder);
        };
        window.Show();
        window.Activate();
    }

    /// <summary>
    /// The window for install (or update) or uninstall, with what it shows decided here once: the mode, the installed
    /// version and the program folder. <paramref name="work"/> is the work of the Install, Update or Uninstall button.
    /// <paramref name="removesSensorService"/>: the uninstall also removes the sensor service (and says so). The self test and the snapshots pass
    /// work that touches nothing.
    /// </summary>
    public static MatSetupWindow Create(bool isUninstall, bool isUpdate, string? installedVersion, string programFolder, Func<MatSetupRun, Task> work,
        bool removesSensorService = false)
    {
        var mode = isUninstall ? MatSetupMode.Uninstall : isUpdate ? MatSetupMode.Update : MatSetupMode.Setup;
        IReadOnlyList<MatSetupStep> steps = mode switch
        {
            MatSetupMode.Uninstall =>
            [
                MatSetupStep.Uninstall(UninstallText(removesSensorService)),
            ],
            MatSetupMode.Update =>
            [
                MatSetupStep.Welcome(string.Empty, Note(T("Ein laufendes ThixSense wird beendet und danach wieder gestartet.", "A running ThixSense is closed and started again afterwards."))),
            ],
            _ =>
            [
                // SETUP-03: for the user, without administrator rights, and where to. The folder on a line of its own: wrapped
                // inside a sentence the path breaks after "C:".
                MatSetupStep.Welcome(
                    T("ThixSense zeigt jeden Sensor deines Computers – Temperaturen, Takt, Last, Lüfter, Laufwerke, Netzwerk und Akku – mit Minimum, Maximum und Durchschnitt, protokolliert und warnt.",
                        "ThixSense shows every sensor of your computer – temperatures, clock, load, fans, drives, network and battery – with minimum, maximum and average, logs them and alerts you."),
                    Note(F("Wird für dein Benutzerkonto installiert – ohne Administratorrechte – nach\n{0}", "Installed for your user account – without administrator rights – to\n{0}", programFolder))),
                MatSetupStep.WithOptions(null, [.. Options()]),
            ],
        };

        var finish = isUninstall
            ? MatSetupStep.Finish(UninstalledText(deleteData: false), offersStart: false)
            : MatSetupStep.Finish(F("ThixSense {0} ist installiert. Öffne es über das Startmenü oder das Symbol im Infobereich.",
                "ThixSense {0} is installed. Open it from the Start menu or the icon in the notification area.", AppInfo.Version));
        var version = isUninstall ? installedVersion ?? AppInfo.Version : AppInfo.Version;
        var window = new MatSetupWindow(new MatSetup(AppInfo.ProductName, version, AppInfo.Channel, mode, steps, work)
        {
            Logo = Ui.Logo,
            WordMark = WordMark(),
            InstalledVersion = installedVersion ?? T("eine ältere Version", "an older version"),
            Finish = finish,
            DeleteDataText = T("Auch meine Daten auf diesem Computer löschen", "Also delete my data on this computer"),
            DeleteDataDescription = T("Die Warnungen, die Protokolle im Datenordner, die Sensor-Einstellungen und die Einstellungen. Ohne Haken bleiben sie für eine spätere Installation erhalten.",
                "The alerts, the logs in the data folder, the sensor settings and the settings. Without the check mark they stay for a later installation."),
        });
        return window;
    }

    /// <summary>
    /// The switches of the Options step from the install options (installer.json, SETUP-08), each on as its default: the same
    /// questions MatLauncher asks before it installs quietly.
    /// </summary>
    internal static IEnumerable<MatSetupOption> Options()
    {
        var config = InstallerOptions.Config;
        if (config.Autostart is { } autostart)
        {
            yield return MatSetupOption.Autostart(T("Im Infobereich, ohne Fenster", "In the notification area, without a window")) with { IsOn = autostart.Default };
        }

        if (config.MinimizeToTray is { } tray)
        {
            yield return new MatSetupOption("tray", TrayBehavior.Title, TrayBehavior.Description, tray.Default);
        }

        if (config.DesktopShortcut is { } shortcut)
        {
            yield return MatSetupOption.DesktopShortcut(T("Ein Startmenü-Eintrag wird immer angelegt", "A Start menu entry is always created")) with { IsOn = shortcut.Default };
        }

        if (config.AutomaticUpdates is { } updates)
        {
            yield return MatSetupOption.AutomaticUpdates(T("Neue Versionen ohne Rückfrage, ThixSense startet danach neu", "New versions without asking, then ThixSense restarts")) with { IsOn = updates.Default };
        }

        // ThixSense opens no files: installer.json offers no file types, so there is no switch for them.
    }

    /// <summary>The answers of the Options step as install choices.</summary>
    internal static InstallChoices Choices(IReadOnlyDictionary<string, bool> options) => new(
        options.TryGetValue("shortcut", out var shortcut) ? shortcut : null,
        options.TryGetValue("autostart", out var autostart) ? autostart : null,
        options.TryGetValue("updates", out var updates) ? updates : null,
        MinimizeToTray: options.TryGetValue("tray", out var tray) ? tray : null);

    /// <summary>The word mark of the title bar ("Thix" and "Sense" in the accent text) for the header of the setup.</summary>
    private static TextBlock WordMark()
    {
        var mark = new TextBlock { FontSize = MatTokens.Type.Fs2xl, FontWeight = Avalonia.Media.FontWeight.SemiBold };
        var accent = new Run("Sense");
        accent.Bind(TextElement.ForegroundProperty, mark.GetResourceObservable("Mat.AccentText"));
        mark.Inlines = [new Run("Thix"), accent];
        return mark;
    }

    /// <summary>A note under the text of a step, in the tint of information.</summary>
    private static InfoBar Note(string text)
    {
        var note = new InfoBar { Margin = new Avalonia.Thickness(0) };
        note.Show(text, InfoSeverity.Info);
        return note;
    }

    /// <summary>What the uninstall removes; with the sensor service it says that this affects every account and needs administrator rights.</summary>
    internal static string UninstallText(bool removesSensorService) => removesSensorService
        ? T("Programm, Startmenü-Eintrag, Desktop-Verknüpfung und Autostart werden entfernt – und der Sensordienst mit dem von ThixSense eingerichteten PawnIO, für alle Benutzer dieses Computers (Windows fragt dafür nach Administratorrechten; ohne sie bleibt der Dienst, der Rest wird trotzdem entfernt). Deine Warnungen, Protokolle und Sensor-Einstellungen bleiben erhalten (und in der MatCloud, wenn verbunden).",
            "The program, the Start menu entry, the desktop shortcut and autostart are removed – and the sensor service with the PawnIO that ThixSense set up, for all users of this computer (Windows asks for administrator rights for it; without them the service stays, the rest is removed anyway). Your alerts, logs and sensor settings stay (and in MatCloud, when connected).")
        : T("Programm, Startmenü-Eintrag, Desktop-Verknüpfung und Autostart werden entfernt. Deine Warnungen, Protokolle und Sensor-Einstellungen bleiben erhalten (und in der MatCloud, wenn verbunden).",
            "The program, the Start menu entry, the desktop shortcut and autostart are removed. Your alerts, logs and sensor settings stay (and in MatCloud, when connected).");

    private static string UninstalledText(bool deleteData) =>
        deleteData ? T("Programm und Daten wurden entfernt.", "The program and the data have been removed.") : T("Das Programm wurde entfernt. Deine Daten bleiben erhalten.", "The program has been removed. Your data stays.");
}
