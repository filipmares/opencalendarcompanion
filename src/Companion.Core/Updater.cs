using System.IO.Compression;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Updatum;

namespace Companion;

// Portable auto-update from GitHub Releases (same approach as Windows Edge Light). Every
// companion exe ships in one ZIP, so updating from either app replaces both.
static class Updater
{
    static UpdatumManager? manager;
    static readonly CheckGate gate = new();

    internal sealed class CheckGate
    {
        readonly object sync = new();
        bool busy, manualStarted, interactive;

        public bool Interactive { get { lock (sync) return interactive; } }

        // Returns true if this caller should run the check now; false if skipped or merged into an active check.
        public bool TryEnter(bool isInteractive)
        {
            lock (sync)
            {
                if (isInteractive) manualStarted = true;
                else if (manualStarted) return false;
                if (busy)
                {
                    if (isInteractive) interactive = true;
                    return false;
                }
                busy = true;
                interactive = isInteractive;
                return true;
            }
        }

        public void Exit()
        {
            lock (sync) { busy = false; interactive = false; }
        }
    }

    internal const string PolicyKey = @"Software\Policies\OpenCompanion";
    internal const string PolicyValue = "DisableUpdateCheck";

    // The registry roots whose DisableUpdateCheck=1 turns updates off, and the only place that question is
    // answered. LocalMachine only, on purpose: the value used to be read from HKCU as well, but a "policy"
    // the signed-in person can write with one reg.exe command is not a policy - it pinned the install to an
    // old build, permanently, and the message sent them to an administrator who had never heard of it.
    // That is the same failure OCC_PIN used to cause from an environment variable (see SkipAutomaticCheck).
    // Adding CurrentUser back here fails APolicyIsNothingTheSignedInUserCanWrite.
    internal static readonly RegistryHive[] PolicyHives = [RegistryHive.LocalMachine];

    // Only a DWORD counts, so a string "1" is not a policy either.
    internal static bool PolicyDisables(object? value) => value is int number && number != 0;

    // IT can turn updates off with DisableUpdateCheck=1 (DWORD) under HKLM\Software\Policies\OpenCompanion.
    internal static bool UpdatesDisabledByPolicy(string keyPath = PolicyKey) => PolicyHives.Any(hive =>
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        using var key = baseKey.OpenSubKey(keyPath);
        return PolicyDisables(key?.GetValue(PolicyValue));
    });

    const string RepoOwner = "shanselman";
    const string RepoName = "opencalendarcompanion";

    internal static UpdatumManager CreateManager(AppInfo app, Architecture architecture) =>
        new(RepoOwner, RepoName, app.Resources.GetName().Version)
        {
            FetchOnlyLatestRelease = true,
            AssetRegexPattern = architecture switch
            {
                Architecture.X64 => @"^OpenCompanion-v\d+\.\d+\.\d+-win-x64\.zip$",
                Architecture.Arm64 => @"^OpenCompanion-v\d+\.\d+\.\d+-win-arm64\.zip$",
                _ => throw new PlatformNotSupportedException("Updates require x64 or ARM64 Windows."),
            },
            AssetExtensionFilter = ".zip",
            InstallUpdateSingleFileExecutableName = app.Id,
        };

    // The text of the update prompt, built from what we control. The changelog arrives here and is
    // deliberately not rendered: it is free text from whoever can publish a release, displayed inside a
    // window that looks like it came from us, one keystroke from running that release on this machine.
    // Reading it first stays possible - it is on the release page, whose address we build ourselves rather
    // than take from the API response - but the author does not get to speak inside our prompt.
    internal static string UpdatePromptText(string appName, string tag, string changelog)
    {
        var releaseUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
        var notes = string.IsNullOrWhiteSpace(changelog)
            ? "No release notes were published for this version."
            : "Release notes are on the release page, not in this box. They are text written by whoever\n" +
              "published this update, and this window is where you decide whether to trust them.";
        return $"{appName} {tag} is available.\n\n{notes}\n\n{releaseUrl}\n\nUpdate and restart now?";
    }

    // Whether to skip the silent background check. Deliberately not tied to OCC_PIN, which exists to keep
    // the popup open during local testing and used to switch updates off here as a side effect: an
    // environment variable that outlives the debugging session that set it pins a machine to an old build
    // forever, and says nothing while doing it. A future fix - including the signature verification this
    // file grew - would then simply never arrive. A debugger is the honest signal, because it is gone the
    // moment the session is. The menu's and the page's "Check for updates" are unaffected either way.
    //
    // The function looks redundant next to its one call site. It exists so that
    // AnEnvironmentVariableCannotSkipUpdates keeps failing if the variable is ever wired back in.
    internal static bool SkipAutomaticCheck(bool debuggerAttached) => debuggerAttached;

    // Both checks an update has to pass before anything on this machine is replaced.
    //
    // The first is that the update is complete: the apps that must always be there ship in one ZIP and
    // updating replaces them, so a release missing one would leave a machine with a calendar that can no
    // longer talk to the people popup. The second is who built it. Every executable in the archive is
    // extracted to a private folder and run through CodeSigning, because the signature lives in the
    // executable and the ZIP around it is not signed and has no published checksum. Extraction writes to a
    // path we build ourselves - never to entry.FullName, which is text from the archive and the usual way
    // out of a staging folder.
    //
    // One window is left open and is worth naming: this verifies a copy, and Updatum then installs the ZIP
    // again. The two happen one after the other on a file in our own user's temp folder, so replacing it in
    // between needs code execution on this machine already - which is the thing this check is a defence
    // against, not a substitute for.
    internal static void ValidateArchive(string path, bool interactive, DiagnosticLog log)
    {
        var staging = Path.Combine(Path.GetTempPath(), "opencompanion-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            // Complete first, then trustworthy: a release that would leave one app behind is a different
            // answer, cheaper to state, and should not be diagnosed by hashing 100 MB of it first.
            // Complete means RequiredIds, not AllIds. Files is optional by upstream's own decision, and
            // demanding an executable a release may legitimately leave out refuses a good update - the
            // self-inflicted outage that refactor exists to avoid.
            var extracted = new List<string>();
            using (var archive = ZipFile.OpenRead(path))
            {
                foreach (var id in AppInfo.RequiredIds)
                    if (archive.GetEntry(id + ".exe") == null)
                        throw new InvalidDataException($"The update is missing {id}.exe. No applications were closed or updated.");

                // Everything the archive carries gets verified, not only what we require: an optional
                // executable still lands on this machine and still runs with the user's rights.
                foreach (var entry in archive.Entries.Where(entry => entry.FullName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                {
                    // Numbered, so two entries that share a file name cannot overwrite each other here.
                    var file = Path.Combine(staging, $"{extracted.Count}-{Path.GetFileName(entry.FullName)}");
                    entry.ExtractToFile(file);
                    extracted.Add(file);
                }
            }

            foreach (var file in extracted)
            {
                var verdict = CodeSigning.Verify(file);
                log.Line($"Update candidate {Path.GetFileName(file)}: {verdict.Verdict} (signer {(string.IsNullOrWhiteSpace(verdict.Publisher) ? "none" : verdict.Publisher)}; {verdict.Detail}).");
                if (verdict.Accepted) continue;
                // The override needs a person watching: an interactive check is one that came from the menu
                // or from the page. The page can ask for that check ("check updates" in the three-dot menu),
                // so this is the one place where a web message can end up accepting an unsigned build - which
                // is why OCC_ALLOW_UNSIGNED_UPDATES still has to be set by somebody with a shell on this
                // machine first, and why that is a debugging switch and not a deployment one.
                if (CodeSigning.OverrideAllowed(interactive, Environment.GetEnvironmentVariable(CodeSigning.OverrideVariable)))
                {
                    log.Line($"Accepted {Path.GetFileName(file)} anyway because {CodeSigning.OverrideVariable}=1 was set while a person was watching the update.");
                    continue;
                }
                throw new InvalidDataException(Refusal(verdict.Verdict));
            }
        }
        finally
        {
            try { Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // What the person sees, in the same box that asked whether to update. Deliberately not "verification
    // failed": an unsigned build is the likely cause, it has happened to this project's own releases, and
    // "contact the publisher" is the wrong instinct when the answer is that a release was cut without the
    // signing credentials.
    internal static string Refusal(CodeSigning.Verdict verdict) => verdict switch
    {
        CodeSigning.Verdict.Unsigned =>
            "That update is not signed, so it was not installed. Releases are signed by their publisher, and an\n" +
            "unsigned one can't be told apart from one that someone put in the release's place.\n\n" +
            "Nothing on this PC was changed.",
        CodeSigning.Verdict.WrongPublisher =>
            "That update was signed by someone other than this app's publisher, so it was not installed.\n\n" +
            "Nothing on this PC was changed.",
        CodeSigning.Verdict.Revoked =>
            "The certificate that signed that update has been revoked, so it was not installed.\n\n" +
            "Nothing on this PC was changed.",
        CodeSigning.Verdict.UntrustedChain =>
            "The certificate that signed that update does not chain to the authority this app trusts, so it was\n" +
            "not installed.\n\nNothing on this PC was changed.",
        CodeSigning.Verdict.Failed =>
            "Windows refused the signature on that update, so it was not installed.\n\nNothing on this PC was changed.",
        _ =>
            "The signature on that update could not be read, so it was not installed.\n\nNothing on this PC was changed.",
    };

    // Updating replaces the exes in place, so it needs to create files in their folder.
    internal static bool CanWriteTo(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        try
        {
            using (File.Create(Path.Combine(folder, $".update-check-{Guid.NewGuid():N}.tmp"), 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception) { return false; }
    }

    public static async Task CheckAsync(AppInfo app, bool interactive)
    {
        if (!interactive)
        {
            // Nothing but a debugger may skip the background check. OCC_PIN used to, silently and forever.
            if (SkipAutomaticCheck(System.Diagnostics.Debugger.IsAttached)) return;
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
        if (!gate.TryEnter(interactive)) return;

        var installing = false;
        try
        {
            if (UpdatesDisabledByPolicy())
            {
                if (gate.Interactive) Prompt($"Updates for {app.Name} are managed by your administrator.", app.Name);
                return;
            }
            // Installed somewhere we can't write (e.g. Program Files on a managed PC): an update can only
            // fail, so don't offer one. IT updates this copy by redeploying the zip.
            var folder = Path.GetDirectoryName(Environment.ProcessPath);
            if (!CanWriteTo(folder))
            {
                if (gate.Interactive) Prompt($"Updates are turned off because {app.Name} can't write to its folder:\n{folder}\n\n" +
                    "Your administrator can update it by replacing the files.", app.Name);
                return;
            }
            manager ??= CreateManager(app, RuntimeInformation.ProcessArchitecture);
            var available = await manager.CheckForUpdatesAsync();
            if (!available)
            {
                if (gate.Interactive) Prompt("You're on the latest version.", app.Name);
                return;
            }
            if (manager.LatestRelease == null || manager.GetCompatibleReleaseAsset(manager.LatestRelease) == null)
            {
                if (gate.Interactive) Prompt("No compatible OpenCompanion update is available for this PC.", app.Name);
                return;
            }
            var tag = manager.LatestRelease?.TagName ?? "a new version";
            // The changelog is measured and passed on purpose, and deliberately not shown: see UpdatePromptText.
            var answer = Prompt(UpdatePromptText(app.Name, tag, manager.GetChangelog(true) ?? ""),
                "Update available", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer != DialogResult.Yes) return;
            installing = true;
            var download = await manager.DownloadUpdateAsync();
            if (download == null) throw new IOException("The update could not be downloaded.");
            ValidateArchive(download.FilePath, gate.Interactive, DiagnosticLog.For(app));
            // Updatum only closes this process; ask the other companion apps to exit so their exes
            // aren't locked while the new files are copied in.
            foreach (var id in AppInfo.AllIds.Where(id => id != app.Id))
                if (EventWaitHandle.TryOpenExisting(CompanionApp.ExitSignalName(id), out var exit)) using (exit) exit.Set();
            if (!await manager.InstallUpdateAsync(download))
                throw new IOException("The update could not be installed.");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Update failed: {ex}");
            if (gate.Interactive || installing) Prompt("Couldn't update:\n" + ex.Message, app.Name);
        }
        finally { gate.Exit(); }
    }

    // An ownerless MessageBox can open on another monitor, behind the TopMost popup, with no taskbar
    // button. Own it with an invisible TopMost window on the monitor under the mouse.
    static DialogResult Prompt(string text, string caption,
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None)
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        using var owner = new Form
        {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true, Opacity = 0,
            StartPosition = FormStartPosition.Manual, Size = new Size(1, 1),
            Location = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2),
        };
        owner.Show();
        owner.Activate();
        return MessageBox.Show(owner, text, caption, buttons, icon);
    }
}
