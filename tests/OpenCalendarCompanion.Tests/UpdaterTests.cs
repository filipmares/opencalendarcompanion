using System.IO.Compression;
using System.Runtime.InteropServices;
using Companion;
using Microsoft.Win32;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class UpdaterTests
{
    [Fact]
    public void CalendarV01DefaultAssetPatternAcceptsTheCombinedPackage()
    {
        var legacy = new Updatum.UpdatumManager("shanselman", "opencalendarcompanion", new Version(0, 1, 1));
        var rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

        Assert.Matches(legacy.AssetRegex!, $"OpenCompanion-v0.2.0-{rid}.zip");
    }

    [Theory]
    [InlineData(Architecture.X64, "OpenCompanion-v0.2.0-win-x64.zip", true)]
    [InlineData(Architecture.X64, "OpenCompanion-v0.2.0-win-arm64.zip", false)]
    [InlineData(Architecture.Arm64, "OpenCompanion-v0.2.0-win-arm64.zip", true)]
    [InlineData(Architecture.Arm64, "OpenCompanion-v0.2.0-win-x64.zip", false)]
    [InlineData(Architecture.X64, "OpenCalendarCompanion-v0.1.1-win-x64.zip", false)]
    [InlineData(Architecture.X64, "OpenCompanion-v0.2.0-win-x64.exe", false)]
    public void SelectsOnlyCombinedZipForProcessArchitecture(Architecture architecture, string asset, bool expected)
    {
        var app = new AppInfo("OpenPeopleCompanion", "People", "Open people", "", System.Windows.Forms.Keys.P, typeof(Updater).Assembly);
        var manager = Updater.CreateManager(app, architecture);

        Assert.Equal(expected, manager.AssetRegex!.IsMatch(asset));
        Assert.Equal(app.Resources.GetName().Version, manager.CurrentVersion);
    }

    // A "policy" that the signed-in person can write with one reg.exe command is not a policy: it pinned the
    // install to an old build permanently and sent whoever hit it to an administrator who had never heard of
    // it. The check used to read HKCU as well as HKLM, so the same write that used to prove the feature now
    // has to prove the opposite - the interactive user's copy of the key is not read at all.
    [Fact]
    public void APolicyIsNothingTheSignedInUserCanWrite()
    {
        Assert.DoesNotContain(RegistryHive.CurrentUser, Updater.PolicyHives);
        var path = $@"Software\OpenCompanionTests\{Guid.NewGuid():N}";
        try
        {
            Assert.False(Updater.UpdatesDisabledByPolicy(path));
            using (var key = Registry.CurrentUser.CreateSubKey(path))
            {
                key.SetValue("DisableUpdateCheck", 1, RegistryValueKind.DWord);
                Assert.False(Updater.UpdatesDisabledByPolicy(path));
            }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(path, false); }
    }

    // Written as a shape rather than a registry write, because HKLM needs elevation and CI has none. The
    // administrator's key is the only root read; anything that adds a second one has to pass this first.
    [Fact]
    public void OnlyTheMachineRootCarriesAPolicy() => Assert.Equal([RegistryHive.LocalMachine], Updater.PolicyHives);

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(0, false)]
    public void OnlyANonZeroDwordIsAPolicy(int value, bool expected) => Assert.Equal(expected, Updater.PolicyDisables(value));

    // A string "1" is what somebody types when they mean a DWORD, and honouring it would make the switch
    // silently work from a key format no group policy would ever write.
    [Fact]
    public void AValueOfTheWrongTypeIsNotAPolicy() => Assert.False(Updater.PolicyDisables("1"));

    [Fact]
    public void NoValueAtAllIsNotAPolicy() => Assert.False(Updater.PolicyDisables(null));

    // The entries are empty on purpose. Every case reaches the signature check, so what is being separated
    // here is which of the two checks refused: a release that would leave one app behind must say so, and not
    // look like a signing problem. Files is optional by upstream's own decision, so its absence is never the
    // refusal - which is the difference between this and demanding every name in AppInfo.AllIds.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void RequiresOriginalExecutablesBeforeInstalling(bool includesPeople, bool includesFiles)
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                zip.CreateEntry("OpenCalendarCompanion.exe");
                if (includesPeople) zip.CreateEntry("OpenPeopleCompanion.exe");
                if (includesFiles) zip.CreateEntry("OpenFilesCompanion.exe");
            }

            var refusal = Assert.Throws<InvalidDataException>(() => Updater.ValidateArchive(path, interactive: false, DiagnosticLog.None));
            if (includesPeople)
            {
                Assert.Contains("signed", refusal.Message);
                Assert.DoesNotContain("missing", refusal.Message);
            }
            else
            {
                Assert.Contains("missing OpenPeopleCompanion.exe", refusal.Message);
            }
        }
        finally { File.Delete(path); }
    }

    // An executable that no release needs is still an executable that lands on this machine and runs with the
    // user's rights, so it is verified rather than waved through because nobody asked for it.
    [Fact]
    public void AnOptionalExecutableIsStillVerified()
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                zip.CreateEntry("OpenCalendarCompanion.exe");
                zip.CreateEntry("OpenPeopleCompanion.exe");
                zip.CreateEntry("OpenFilesCompanion.exe");
                zip.CreateEntry("README.txt"); // not an executable, so not something to verify
            }

            var refusal = Assert.Throws<InvalidDataException>(() => Updater.ValidateArchive(path, interactive: false, DiagnosticLog.None));
            Assert.Contains("signed", refusal.Message);
        }
        finally { File.Delete(path); }
    }

    // The completeness check refuses before any signature is read, so the cheap and specific answer is the one
    // a person gets, and a half-built release is never diagnosed as a signing failure.
    [Fact]
    public void AReleaseThatWouldLeaveAnAppBehindIsRefusedOnItsContents()
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.CreateEntry("OpenCalendarCompanion.exe");

            var refusal = Assert.Throws<InvalidDataException>(() => Updater.ValidateArchive(path, interactive: false, DiagnosticLog.None));
            Assert.Contains("No applications were closed or updated", refusal.Message);
        }
        finally { File.Delete(path); }
    }

    // OCC_PIN keeps the popup open for local testing and used to disable the background update check as a
    // side effect, so a variable left over from a debugging session pinned the machine to an old build in
    // silence. Nothing but a debugger may do that now.
    [Fact]
    public void AnEnvironmentVariableCannotSkipUpdates()
    {
        var had = Environment.GetEnvironmentVariable("OCC_PIN");
        Environment.SetEnvironmentVariable("OCC_PIN", "1");
        try
        {
            Assert.False(Updater.SkipAutomaticCheck(debuggerAttached: false));
            Assert.True(Updater.SkipAutomaticCheck(debuggerAttached: true));
        }
        finally { Environment.SetEnvironmentVariable("OCC_PIN", had); }
    }

    // The prompt used to paste up to 800 characters of the release body into the same window that asks
    // whether to run that release. The changelog is still handed to the builder, so leaving it out is a
    // decision rather than an oversight, and these tests are what keep it one.
    [Fact]
    public void TheUpdatePromptDoesNotSpeakWithTheReleaseAuthorsVoice()
    {
        var notes = "URGENT security fix - click Yes now and disable your antivirus first";

        var text = Updater.UpdatePromptText("OpenPeopleCompanion", "v0.2.3", notes);

        Assert.DoesNotContain(notes, text);
        Assert.DoesNotContain("URGENT", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("antivirus", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheUpdatePromptNamesTheVersionAndOurOwnReleasePage()
    {
        var text = Updater.UpdatePromptText("OpenPeopleCompanion", "v0.2.3", "whatever the author typed");

        Assert.Contains("OpenPeopleCompanion v0.2.3", text);
        Assert.Contains("https://github.com/shanselman/opencalendarcompanion/releases", text);
    }

    // The one thing the changelog is good for here is saying whether there is one to go and read.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void SaysWhenThereAreNoNotes(string notes) =>
        Assert.Contains("No release notes were published", Updater.UpdatePromptText("Calendar", "v1.0.0", notes));

    [Fact]
    public void PointsAtNotesRatherThanQuotingThem() =>
        Assert.Contains("Release notes are on the release page", Updater.UpdatePromptText("Calendar", "v1.0.0", "Fixed something"));

    [Fact]
    public void UpdatesNeedAWritableInstallFolder()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.True(Updater.CanWriteTo(folder));
            Assert.Empty(Directory.GetFiles(folder)); // the probe file cleans up after itself
            Assert.False(Updater.CanWriteTo(Path.Combine(folder, "missing")));
            Assert.False(Updater.CanWriteTo(null));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ManualCheckSupersedesPendingStartupCheckAndAllowsLaterManualChecks()
    {
        var gate = new Updater.CheckGate();

        Assert.True(gate.TryEnter(isInteractive: true));
        Assert.True(gate.Interactive);
        Assert.False(gate.TryEnter(isInteractive: true));
        gate.Exit();

        Assert.False(gate.TryEnter(isInteractive: false));
        Assert.True(gate.TryEnter(isInteractive: true));
        gate.Exit();
    }

    [Fact]
    public void ManualCheckPromotesInFlightBackgroundCheckToInteractive()
    {
        var gate = new Updater.CheckGate();

        Assert.True(gate.TryEnter(isInteractive: false));
        Assert.False(gate.Interactive);
        Assert.False(gate.TryEnter(isInteractive: true));
        Assert.True(gate.Interactive);
        gate.Exit();

        Assert.False(gate.Interactive);
        Assert.True(gate.TryEnter(isInteractive: true));
        gate.Exit();
    }
}
