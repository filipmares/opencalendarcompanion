using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

// The diagnostics log exists to be sent to somebody else, so its guarantees are about what leaves the
// machine, not about what the app does with it.
public class DiagnosticLogTests : IDisposable
{
    const string Header = "eyJhbGciOiJSUzI1NiIsImtpZCI6IjNjVEt4In0";
    const string Payload = "eyJhdWQiOiJodHRwczovL291dGxvb2sub2ZmaWNlLmNvbSIsInNjcCI6IkNhbGVuZGFycy5SZWFkIn0";
    const string Signature = "ZmFrZS1zaWduYXR1cmUtdGhhdC1sb29rcy1saWtlLWEtUlMtU2lnbmF0dXJl";
    static readonly string Jwt = $"{Header}.{Payload}.{Signature}";

    readonly string folder = Path.Combine(Path.GetTempPath(), "occ-diagtests-" + Guid.NewGuid().ToString("N"));

    public DiagnosticLogTests()
    {
        Directory.CreateDirectory(folder);
        // A developer running the suite with the switch set must not change what the tests see, and the
        // switch is process-wide, so it is cleared before each case rather than once for the class.
        Environment.SetEnvironmentVariable(DiagnosticLog.EnvVar, null);
    }

    string TraceFile => Path.Combine(folder, DiagnosticLog.FolderName, DiagnosticLog.FileName);

    [Fact]
    public void StaysOffUnlessSomebodyAsksForIt()
    {
        var log = new DiagnosticLog(folder);
        Assert.False(log.Enabled);
        log.Line("nothing of this is written anywhere");
        Assert.False(File.Exists(TraceFile));
    }

    [Fact]
    public void AFileInTheDataFolderTurnsItOnWithoutADevelopersShell()
    {
        // The bug happens on a machine with a released build on it, in front of a person who has no
        // solution to open. Dropping one file next to the app's own data has to be enough.
        File.WriteAllText(Path.Combine(folder, DiagnosticLog.MarkerFileName), "");
        var log = new DiagnosticLog(folder);
        Assert.True(log.Enabled);
        Assert.NotNull(log.FilePath);

        log.Line("Refused a token from https://outlook.example");
        var written = File.ReadAllText(log.FilePath!);
        Assert.Contains("Refused a token from https://outlook.example", written);
        // And it says what it is, because it arrives in somebody's inbox without its author present.
        Assert.Contains("never tokens", written);
    }

    [Fact]
    public void OneSessionGetsOneBannerHoweverManyPartsOpenTheLog()
    {
        // The token capture, the popup's bridge and the calendar source each hold a log. The file is one
        // session's record, so it may not start with three banners claiming to be three sessions.
        File.WriteAllText(Path.Combine(folder, DiagnosticLog.MarkerFileName), "");
        var first = new DiagnosticLog(folder);
        var second = new DiagnosticLog(folder);
        var third = new DiagnosticLog(folder);
        first.Line("load 1: navigating");
        second.Line("ignored a web message");
        third.Line("read 3 events");

        var written = File.ReadAllText(TraceFile);
        Assert.Equal(1, written.Split("diagnostics on at").Length - 1);
        Assert.Contains("load 1: navigating", written);
        Assert.Contains("ignored a web message", written);
        Assert.Contains("read 3 events", written);
    }

    [Fact]
    public void TheEnvironmentSwitchStillWorksWithoutAFile()
    {
        Environment.SetEnvironmentVariable(DiagnosticLog.EnvVar, "1");
        try
        {
            Assert.True(new DiagnosticLog(folder).Enabled);
        }
        finally
        {
            Environment.SetEnvironmentVariable(DiagnosticLog.EnvVar, null);
        }
    }

    [Fact]
    public void DoesNotWriteATokenCarriedInAHeader()
    {
        var line = DiagnosticLog.Sanitise($"Stored an Authorization header: Bearer {Jwt} for outlook");
        Assert.DoesNotContain(Payload, line);
        Assert.DoesNotContain(Signature, line);
        Assert.Contains("[token]", line);
        // The part that made the line worth writing survives.
        Assert.Contains("for outlook", line);
    }

    [Fact]
    public void DoesNotWriteATokenThatAppearsWithoutItsScheme()
    {
        var line = DiagnosticLog.Sanitise($"Claims read from {Jwt}");
        Assert.DoesNotContain(Payload, line);
        Assert.Contains("[token]", line);
    }

    [Fact]
    public void LeavesAnOrdinaryLineAlone()
    {
        const string ordinary = "Blocked the sign-in window from navigating to https://example.invalid.";
        Assert.Equal(ordinary, DiagnosticLog.Sanitise(ordinary));
    }

    [Fact]
    public void StopsGrowingHoweverLongTheSessionRuns()
    {
        Directory.CreateDirectory(Path.Combine(folder, DiagnosticLog.FolderName));
        File.WriteAllText(TraceFile, new string('x', (int)DiagnosticLog.SizeCap + 1024));
        File.WriteAllText(Path.Combine(folder, DiagnosticLog.MarkerFileName), "");
        var log = new DiagnosticLog(folder);
        Assert.True(log.Enabled);
        log.Line("a line after the file got big");
        var written = File.ReadAllText(TraceFile);
        Assert.Contains("earlier lines dropped", written);
        Assert.Contains("a line after the file got big", written);
        Assert.True(new FileInfo(TraceFile).Length < DiagnosticLog.SizeCap);
    }

    [Fact]
    public void TurningItOnMidSessionStillCapturesTheRest()
    {
        // The interesting sign-in frequently happens once, and the person who sees it realises only
        // afterwards that a trace would have helped. A switch that needed a restart would miss it.
        var log = new DiagnosticLog(folder);
        log.Line("this one is lost, diagnostics were off");
        Assert.False(File.Exists(TraceFile));

        File.WriteAllText(Path.Combine(folder, DiagnosticLog.MarkerFileName), "");
        log.Line("the sign-in that misbehaved");
        Assert.Contains("the sign-in that misbehaved", File.ReadAllText(TraceFile));
    }

    [Fact]
    public void ADiagnosticFileIsNeverWorthFailingTheSignIn()
    {
        // Something already sits where the diagnostics folder would go. The sign-in has to carry on as if
        // diagnostics had never been heard of, and must not keep trying on every line.
        File.WriteAllText(Path.Combine(folder, DiagnosticLog.MarkerFileName), "");
        File.WriteAllText(Path.Combine(folder, DiagnosticLog.FolderName), "occupied");
        var log = new DiagnosticLog(folder);
        Assert.False(log.Enabled);
        log.Line("this must not throw");
        log.Line("and neither does this");
    }

    // The probe marker is a diagnostics switch too: asking to see every request is asking for a trace. The
    // two cases beside it are the ones that would be silently wrong - a probe that turns logging on but
    // never reports, and a probe that is off.
    [Fact]
    public void TheProbeMarkerStartsTheSameLog()
    {
        File.WriteAllText(Path.Combine(folder, DiagnosticLog.ProbeMarkerFileName), "");
        var log = new DiagnosticLog(folder);
        Assert.True(log.Enabled);
        Assert.True(log.ProbeEnabled);
        log.Line("Probe: https://graph.microsoft.com/v1.0/… (without an Authorization header).");
        Assert.Contains("graph.microsoft.com", File.ReadAllText(TraceFile));
    }

    [Fact]
    public void TheProbeIsOffWhenOnlyTheOrdinaryMarkerIsOn()
    {
        // Otherwise the chatty mode would be the default for everyone who turns diagnostics on to look at
        // one sign-in, and the file would hold nothing but request lines by the time they looked.
        File.WriteAllText(Path.Combine(folder, DiagnosticLog.MarkerFileName), "");
        var log = new DiagnosticLog(folder);
        Assert.True(log.Enabled);
        Assert.False(log.ProbeEnabled);
    }

    [Fact]
    public void TheProbeCanBeTurnedOnWhileTheAppIsRunning()
    {
        // Same reason as the on-marker: the call worth seeing may only happen once, and it may be in the
        // window that starts after somebody realises they need it.
        File.WriteAllText(Path.Combine(folder, DiagnosticLog.MarkerFileName), "");
        var log = new DiagnosticLog(folder);
        Assert.False(log.ProbeEnabled);
        File.WriteAllText(Path.Combine(folder, DiagnosticLog.ProbeMarkerFileName), "");
        Assert.True(log.ProbeEnabled);
        File.Delete(Path.Combine(folder, DiagnosticLog.ProbeMarkerFileName));
        Assert.False(log.ProbeEnabled);
    }

    public void Dispose()
    {
        try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
