using System.IO.Compression;
using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

// Whether an update is allowed to become a program on this machine. Two halves: what Windows says about the
// signature, and which identities this app has decided to accept. The second half is the part worth testing
// exhaustively, because it is the part that can be wrong without anybody noticing until an update is refused
// - or, the other way round, accepted from somebody who should not be able to publish one.
public class CodeSigningTests : IDisposable
{
    // The identity measured from the published release: Subject CN=Scott Hanselman, issued by
    // "Microsoft ID Verified CS AOC CA 04" up to "Microsoft Identity Verification Root Certificate Authority
    // 2020". Written down as data so the policy is tested against what production actually presents, not
    // against whatever the code happens to name.
    const string Publisher = "Scott Hanselman";
    static readonly string[] RealChain =
    [
        "Scott Hanselman",
        "Microsoft ID Verified CS AOC CA 04",
        "Microsoft ID Verified Code Signing PCA 2021",
        "Microsoft Identity Verification Root Certificate Authority 2020",
    ];

    static CodeSigning.Verdict Judge(bool signed = true, bool revoked = false, string? publisher = Publisher, string[]? chain = null, bool revocationReachable = true) =>
        CodeSigning.Judge(signed, revoked, publisher, chain ?? RealChain, revocationReachable);

    // The failure this whole step risks causing: an updater that refuses its own legitimate releases, on
    // machines where nobody can tell that the app chose not to update rather than failing to.
    [Fact]
    public void TheIdentityProductionActuallyPresentsIsAccepted() =>
        Assert.Equal(CodeSigning.Verdict.Trusted, Judge());

    [Fact]
    public void ANameIsMatchedExactlyAndNotAsAPrefix()
    {
        // A CA willing to put a longer name on a certificate, or a different person with the same first two
        // words, must not satisfy the pin.
        foreach (var impersonation in new[] { "Scott Hanselman Ltd", "Scott Hanselman Jr.", "Scott Hanselmanx", "not Scott Hanselman" })
            Assert.Equal(CodeSigning.Verdict.WrongPublisher, Judge(publisher: impersonation));
        // Case is not part of a name.
        Assert.Equal(CodeSigning.Verdict.Trusted, Judge(publisher: "scott hanselman"));
    }

    // The list exists so a change of identity can be staged rather than flipped: during a cutover, releases
    // signed with the old name have to keep installing on machines that only know the new one. What is
    // assertable without mutating shared statics is the invariant the crossover relies on - that every listed
    // identity is accepted and that the comparison is a set rather than a special case for one string.
    [Fact]
    public void EveryPinnedIdentityIsAcceptedAndThePinIsASet()
    {
        Assert.NotEmpty(CodeSigning.PublisherCommonNames);
        foreach (var allowed in CodeSigning.PublisherCommonNames)
            Assert.Equal(CodeSigning.Verdict.Trusted, Judge(publisher: allowed));
        Assert.DoesNotContain("OpenCompanion", CodeSigning.PublisherCommonNames);   // nothing has moved yet
    }

    [Fact]
    public void AFileWithoutASignatureIsRefused() =>
        Assert.Equal(CodeSigning.Verdict.Unsigned, Judge(signed: false));

    [Fact]
    public void ASignatureWithNoNameBehindItIsRefused()
    {
        Assert.Equal(CodeSigning.Verdict.WrongPublisher, Judge(publisher: null));
        Assert.Equal(CodeSigning.Verdict.WrongPublisher, Judge(publisher: ""));
        Assert.Equal(CodeSigning.Verdict.WrongPublisher, Judge(publisher: "   "));
    }

    [Fact]
    public void ARevokedCertificateIsRefusedHoweverWellItOtherwiseLooks()
    {
        // Checked before the name, because "the certificate that signed this was taken back" is the one fact
        // that should override everything else, including a publisher that is otherwise trusted.
        Assert.Equal(CodeSigning.Verdict.Revoked, Judge(revoked: true));
    }

    // The half the plan's draft got the wrong way round: it asked for a certificate thumbprint allowlist.
    // The signing certificate measured on the shipped release is valid three days, so every release carries a
    // different thumbprint, and a thumbprint pin would stop updates within a week. This asserts the policy
    // holds together on the chain instead - which is the part that survives a new certificate.
    [Fact]
    public void TrustComesFromTheChainRatherThanFromOneCertificate()
    {
        Assert.Equal(CodeSigning.Verdict.Trusted, Judge(chain: RealChain));
        // Same publisher, chain that stops at a CA nobody anchors on: a self-signed certificate can carry any
        // name, so the name alone is not what is trusted.
        Assert.Equal(CodeSigning.Verdict.UntrustedChain, Judge(chain: ["Scott Hanselman"]));
        Assert.Equal(CodeSigning.Verdict.UntrustedChain, Judge(chain:
            ["Scott Hanselman", "Evil CA", "Some Other Root"]));
    }

    [Fact]
    public void ACertificateThatCannotBeCheckedForRevocationStillUpdates()
    {
        // A proxy that blocks CRL and OCSP is an everyday office, and the casualty of refusing there would be
        // machines that never receive a security fix. Refusal is for a certificate known to be revoked, which
        // is the case above.
        Assert.Equal(CodeSigning.Verdict.RevocationUnknown, Judge(revocationReachable: false));
    }

    [Fact]
    public void OnlyThoseTwoVerdictsLetAnUpdateThrough()
    {
        foreach (var verdict in new[] { CodeSigning.Verdict.Trusted, CodeSigning.Verdict.RevocationUnknown })
            Assert.True(new CodeSigning.Result(verdict, Publisher, [], "").Accepted);
        foreach (var verdict in new[]
                 {
                     CodeSigning.Verdict.Unsigned, CodeSigning.Verdict.Revoked, CodeSigning.Verdict.WrongPublisher,
                     CodeSigning.Verdict.UntrustedChain, CodeSigning.Verdict.Unreadable, CodeSigning.Verdict.Failed,
                 })
            Assert.False(new CodeSigning.Result(verdict, Publisher, [], "").Accepted);
    }

    readonly string folder = Path.Combine(Path.GetTempPath(), "occ-sign-tests-" + Guid.NewGuid().ToString("N"));

    public CodeSigningTests() => Directory.CreateDirectory(folder);

    string UnsignedExecutable()
    {
        // This assembly is a PE with no signature, which is exactly what a dev build looks like, and it is
        // already on disk. Renamed to .exe because that is the shape the updater will hand over.
        var copy = Path.Combine(folder, Path.GetFileNameWithoutExtension(Path.GetRandomFileName()) + ".exe");
        File.Copy(typeof(CodeSigningTests).Assembly.Location, copy);
        return copy;
    }

    [Fact]
    public void AnUnsignedProgramIsRefusedByTheRealCheckNotJustThePolicy()
    {
        var result = CodeSigning.Verify(UnsignedExecutable());
        Assert.Equal(CodeSigning.Verdict.Unsigned, result.Verdict);
        Assert.False(result.Accepted);
        // Nothing was invented for the log: the string Windows gave is what a report would carry.
        Assert.False(string.IsNullOrWhiteSpace(result.Detail));
    }

    [Fact]
    public void SomethingThatIsNotAnExecutableIsRefusedAndDoesNotThrow()
    {
        // The updater is handed whatever a ZIP contains, and a ZIP can contain anything.
        var file = Path.Combine(folder, "not-a-program.exe");
        File.WriteAllText(file, "this is a text file wearing an exe suffix");
        Assert.False(CodeSigning.Verify(file).Accepted);
    }

    [Fact]
    public void AMissingFileIsRefusedAndDoesNotThrow() =>
        Assert.False(CodeSigning.Verify(Path.Combine(folder, "never-written.exe")).Accepted);

    // The escape hatch exists for whoever builds this app, and the way it fails matters: a variable that made
    // an untrusted update installable in an unattended background check would reinstate the silent install
    // this step was written to prevent, which is the mistake step 4.4 recorded for OCC_PIN.
    [Fact]
    public void TheEscapeHatchNeedsAPersonInTheRoom()
    {
        Assert.True(CodeSigning.OverrideAllowed(interactive: true, "1"));
        Assert.False(CodeSigning.OverrideAllowed(interactive: false, "1"));
        Assert.False(CodeSigning.OverrideAllowed(interactive: true, null));
        Assert.False(CodeSigning.OverrideAllowed(interactive: true, ""));
        Assert.False(CodeSigning.OverrideAllowed(interactive: true, "0"));
    }

    // What the person is told. Two things every variant has to get right: it says nothing was changed, because
    // the reader needs to know whether to worry about this machine, and it does not quote a Windows error,
    // which reads like an attack when the real cause is a release cut without signing credentials.
    [Fact]
    public void EveryRefusalSaysTheMachineIsUntouchedAndQuitsNoErrorCode()
    {
        foreach (var verdict in Enum.GetValues<CodeSigning.Verdict>())
        {
            var message = Updater.Refusal(verdict);
            Assert.Contains("not installed", message);
            Assert.Contains("Nothing on this PC was changed", message);
            Assert.DoesNotContain("0x", message);
        }
    }

    [Fact]
    public void AnUnsignedReleaseIsExplainedAsAnUnsignedRelease() =>
        Assert.Contains("not signed", Updater.Refusal(CodeSigning.Verdict.Unsigned));

    // A ZIP whose entries are fine but whose executables are unsigned has to be stopped by the signature check
    // rather than the file-name check, and the two refusals must not be confused.
    [Fact]
    public void ACompleteButUnsignedUpdateFailsOnTheSignatureNotTheFileNames()
    {
        var zip = Path.Combine(folder, "update.zip");
        var unsigned = UnsignedExecutable();
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (var id in AppInfo.AllIds)
            {
                using var entry = archive.CreateEntry(id + ".exe").Open();
                using var from = File.OpenRead(unsigned);
                from.CopyTo(entry);
            }

        var refusal = Assert.Throws<InvalidDataException>(() => Updater.ValidateArchive(zip, interactive: false, DiagnosticLog.None));
        Assert.Contains("not signed", refusal.Message);
        Assert.DoesNotContain("missing", refusal.Message);
    }

    // The only coverage of the happy path through wintrust, because the signed binaries this would assert on
    // are 50 MB each and cannot live in a repository. It is quiet when the sample is absent, which is why the
    // policy above is asserted against the names measured from the real certificate rather than left to this:
    //     $env:OCC_SIGNED_SAMPLE = "<path to OpenCalendarCompanion.exe from a release zip>"
    // and it has been run green against the shipped v0.2.1 here.
    [Fact]
    public void AReleaseSignedByTheRealPublisherPassesEndToEnd()
    {
        var sample = Environment.GetEnvironmentVariable("OCC_SIGNED_SAMPLE");
        if (string.IsNullOrWhiteSpace(sample)) return;
        Assert.True(File.Exists(sample), "OCC_SIGNED_SAMPLE must point to an existing signed release executable.");

        var result = CodeSigning.Verify(sample);
        Assert.Equal(CodeSigning.Verdict.Trusted, result.Verdict);
        Assert.Equal(CodeSigning.PublisherCommonName, result.Publisher);
        Assert.Contains(CodeSigning.TrustAnchorCommonNames[0], result.Chain);
    }

    public void Dispose()
    {
        try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
