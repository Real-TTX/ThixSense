using System.Diagnostics;
using System.Runtime.Versioning;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>
/// macOS: ThixSense is an app bundle (ThixSense.app, usually in /Applications). There is no setup - the user drags
/// the app from the disk image into "Programme" and removes it by moving it to the bin.
/// An update replaces the whole bundle: the downloaded zip is unpacked with ditto, and a short shell script waits until
/// ThixSense has ended, swaps the bundles (the old one comes back if that fails) and opens ThixSense in the tray again.
/// A bundle that cannot be swapped where it is (<see cref="ReplaceBlocker(string)"/>) gets no update at all: nothing is downloaded.
/// </summary>
public static class MacAppBundle
{
    /// <summary>The bundle this process runs from (…/ThixSense.app/Contents/MacOS/ThixSense), or null.</summary>
    public static string? Current => BundleOf(Environment.ProcessPath);

    internal static string? BundleOf(string? executablePath)
    {
        var macOsFolder = Path.GetDirectoryName(executablePath ?? "");
        var contents = Path.GetDirectoryName(macOsFolder ?? "");
        var bundle = Path.GetDirectoryName(contents ?? "");
        return bundle is not null && bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(Path.GetFileName(macOsFolder), "MacOS", StringComparison.Ordinal) &&
               string.Equals(Path.GetFileName(contents), "Contents", StringComparison.Ordinal)
            ? bundle
            : null;
    }

    /// <summary>
    /// Why the update script could not swap <paramref name="bundle"/> (it renames the bundle in its folder), in words with what to do – or null.
    /// Run from the disk image (read-only), moved by App Translocation into a read-only folder (opened from Downloads with the quarantine
    /// flag), or in a folder this account may not write (a standard user and an administrator's "Programme"): the swap would fail, and the old
    /// version would start again and try again.
    /// </summary>
    public static string? ReplaceBlocker(string bundle) => ReplaceBlocker(bundle, CanWriteFolder);

    internal static string? ReplaceBlocker(string bundle, Func<string, bool> canWriteFolder)
    {
        var moveHint = T("ThixSense in den Programme-Ordner ziehen und von dort öffnen, dann aktualisiert es sich selbst.",
            "Drag ThixSense into the Applications folder and open it from there, then it updates itself.");
        var normalized = bundle.Replace('\\', '/');
        if (normalized.Contains("/AppTranslocation/", StringComparison.Ordinal))
        {
            return F("macOS hat ThixSense in einen schreibgeschützten Ordner verlegt (App Translocation), dort kann es sich nicht aktualisieren. {0}",
                "macOS moved ThixSense to a read-only folder (App Translocation), where it cannot update itself. {0}", moveHint);
        }

        var folder = Path.GetDirectoryName(bundle);
        if (folder is not null && canWriteFolder(folder))
        {
            return null;
        }

        return normalized.StartsWith("/Volumes/", StringComparison.Ordinal)
            ? F("ThixSense läuft direkt vom Disk-Image (oder einem schreibgeschützten Laufwerk) und kann sich dort nicht aktualisieren. {0}",
                "ThixSense runs directly from the disk image (or a read-only drive) and cannot update itself there. {0}", moveHint)
            : T("Dieses Benutzerkonto darf ThixSense in seinem Ordner nicht ersetzen. Ein Administrator installiert das Update – oder "
                + "ThixSense in den eigenen Programme-Ordner (im Benutzerordner) ziehen und von dort öffnen.",
                "This user account may not replace ThixSense in its folder. An administrator installs the update – or "
                + "drag ThixSense into your own Applications folder (in your home folder) and open it from there.");
    }

    /// <summary>Whether a file can be made (and removed again) in <paramref name="folder"/>: what renaming the bundle there needs.</summary>
    internal static bool CanWriteFolder(string folder)
    {
        var probe = Path.Combine(folder, $".thixsense-update-check-{Guid.NewGuid():N}");
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("macos")]
    internal static void StartReplacement(string zipFile)
    {
        var bundle = Current ?? throw new BusinessException(T("Nur die installierte ThixSense.app kann sich aktualisieren.", "Only the installed ThixSense.app can update itself."));
        var unpacked = Path.Combine(AppPaths.UpdateDirectory, "unpacked");
        if (Directory.Exists(unpacked))
        {
            Directory.Delete(unpacked, recursive: true);
        }

        Run("/usr/bin/ditto", "-x", "-k", zipFile, unpacked);
        var newBundle = Directory.GetDirectories(unpacked, "*.app").FirstOrDefault()
                        ?? throw new BusinessException(T("Das Update enthält keine ThixSense.app.", "The update contains no ThixSense.app."));

        var script = Path.Combine(AppPaths.UpdateDirectory, "replace-app.sh");
        File.WriteAllText(script, ReplacementScript(Environment.ProcessId, bundle, newBundle, Path.Combine(AppPaths.LogDirectory, "update.log")));
        Log.Info($"Replacing {bundle} after the exit of process {Environment.ProcessId}");
        StartDetached(script);
    }

    /// <summary>The script that swaps the bundles. Paths are passed as single-quoted shell words.</summary>
    internal static string ReplacementScript(int processId, string bundle, string newBundle, string logFile) => $"""
        #!/bin/sh
        # Written by ThixSense: replaces the app bundle once ThixSense has ended.
        BUNDLE={Quote(bundle)}
        NEW={Quote(newBundle)}
        LOG={Quote(logFile)}
        while kill -0 {processId} 2>/dev/null; do sleep 0.5; done
        rm -rf "$BUNDLE.old"
        if mv "$BUNDLE" "$BUNDLE.old" && mv "$NEW" "$BUNDLE"; then
          rm -rf "$BUNDLE.old"
          echo "$(date) update installed" >> "$LOG"
        else
          [ -d "$BUNDLE" ] || mv "$BUNDLE.old" "$BUNDLE"
          echo "$(date) update failed, previous version kept" >> "$LOG"
        fi
        xattr -dr com.apple.quarantine "$BUNDLE" 2>/dev/null
        open "$BUNDLE" --args --tray

        """;

    /// <summary>
    /// Starts the script so that it outlives ThixSense. macOS ends what a program leaves behind: started at sign-in, ThixSense is the job of a LaunchAgent, and
    /// launchd kills the rest of its process group (the update was never installed and ThixSense stayed away until the next sign-in); after a program
    /// of the Dock the login window sends SIGTERM about a second later. So the script gets a process group of its own ("set -m"; bash by name: dash and zsh
    /// cannot do that without a terminal) and ignores SIGTERM. When the shell has ended, the script is on its own.
    /// </summary>
    internal static void StartDetached(string script)
    {
        using var shell = Process.Start(new ProcessStartInfo("/bin/bash")
        {
            ArgumentList = { "-c", "trap '' TERM; set -m; /bin/sh \"$1\" </dev/null >/dev/null 2>&1 &", "bash", script },
            UseShellExecute = false,
        })!;
        shell.WaitForExit();
    }

    internal static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static void Run(string program, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new BusinessException(F("Das Update konnte nicht entpackt werden: {0}", "The update could not be unpacked: {0}", errors.Trim()));
        }
    }
}
