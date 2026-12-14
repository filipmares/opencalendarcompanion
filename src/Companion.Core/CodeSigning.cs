using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Companion;

// Whether an update is allowed to run on this machine.
//
// The updater used to install whatever the newest release contained, after checking that two file names
// appeared in the ZIP. Whoever can publish a release could therefore put code on every machine that has
// this installed, in a folder a user owns, pointed at by the Run key - and the machine would have no way to
// notice. Authenticode is how Windows already answers "who built this file, and has it changed since", so
// this asks Windows rather than inventing a scheme: the file hash, the chain, and the revocation state come
// from wintrust, and what is decided here is only which identities the answer is allowed to name.
//
// What is deliberately NOT the anchor, both measured on the published release rather than assumed:
//
//   - The certificate thumbprint. The signing certificate is valid 2026-11-30 20:39 UTC to
//     2026-12-03 20:39 UTC - three days. Every release is signed by a different short-lived leaf, so a
//     thumbprint allowlist would stop updates within a week, and the person affected would see an app that
//     refuses its own legitimate update.
//   - The validity dates. The leaf expires almost immediately; what keeps an installed file verifying
//     afterwards is the counter-signed timestamp, which is why no expiry check is added on top. WinVerifyTrust
//     evaluates at signing time when a timestamp is present, and fails without one.
//
// What IS the anchor: the publisher's own name, and the root the chain must reach. Both are decisions about
// identity, which is the thing a stolen build pipeline cannot forge without also buying a certificate that
// says the same name.
static class CodeSigning
{
    // The identities releases are signed with, measured on the shipped OpenCompanion-v0.2.1-win-x64.zip:
    // Subject CN=Scott Hanselman, O=Scott Hanselman, L=Forest Grove, S=Oregon, C=US, issued by
    // "Microsoft ID Verified CS AOC CA 04" under "Microsoft ID Verified Code Signing PCA 2021".
    //
    // A list rather than one name, so that moving to a different identity is a one-line change here instead of
    // a change to the comparison too: during a cutover both names have to be trusted at once, because the app
    // that knows the new name must reach machines that still receive releases signed with the old one. An
    // organisation identity from the same service chains to the same root, so this list is the only thing
    // that has to widen.
    //
    // Today it holds an individual's name, from Azure Trusted Signing with a personally verified identity.
    // Until it is changed, a release signed under any other name is refused here, which is the point.
    internal static readonly string[] PublisherCommonNames = ["Scott Hanselman"];

    // Kept for callers that want the current identity (tests, and the diagnostic line that names it).
    internal static string PublisherCommonName => PublisherCommonNames[0];

    // The root the chain has to reach: Microsoft's identity-verification root, not any root in the machine's
    // store. Without this, "the publisher name matches" would also be satisfied by a self-signed certificate
    // with a matching name on a machine whose store was tampered with, and by any other CA that happens to be
    // trusted locally.
    internal static readonly string[] TrustAnchorCommonNames =
    [
        "Microsoft Identity Verification Root Certificate Authority 2020",
    ];

    // What the check decided, phrased for the two audiences: the user, who needs to know whether to worry,
    // and the log, where "why was this refused" has to survive to somebody else's machine.
    internal enum Verdict
    {
        Trusted,
        Unsigned,
        Revoked,
        WrongPublisher,
        UntrustedChain,
        // Windows could not reach a revocation list. Not a refusal: a proxy or a captive network that
        // blocks CRL and OCSP would otherwise stop security updates arriving, which is the worse failure.
        // Refusing a certificate that is merely unreachable punishes the wrong party.
        RevocationUnknown,
        Unreadable,
        // Windows refused and none of the specific cases above fits: a chain to an untrusted root, a hash
        // mismatch, a signature whose format this Windows build will not evaluate. The hresult goes into
        // Detail, which is what makes this verdict actionable rather than a shrug.
        Failed,
    }

    internal readonly record struct Result(Verdict Verdict, string Publisher, IReadOnlyList<string> Chain, string Detail)
    {
        public bool Accepted => Verdict is Verdict.Trusted or Verdict.RevocationUnknown;
    }

    // The whole policy, as a function of names and two facts, so it can be read and tested without a
    // signature to test against.
    internal static Verdict Judge(bool hasSignature, bool revoked, string? publisher, IEnumerable<string> chainNames, bool revocationReachable)
    {
        if (!hasSignature) return Verdict.Unsigned;
        if (revoked) return Verdict.Revoked;
        if (string.IsNullOrWhiteSpace(publisher)) return Verdict.WrongPublisher;
        // Exact names, not prefixes or substrings: "Scott Hanselman" must not be satisfied by
        // "Scott Hanselman Ltd Impersonation" or by a CA willing to issue for a longer string.
        if (!PublisherCommonNames.Any(allowed => string.Equals(publisher, allowed, StringComparison.OrdinalIgnoreCase)))
            return Verdict.WrongPublisher;
        var reached = chainNames.Any(name => TrustAnchorCommonNames.Any(anchor =>
            string.Equals(name, anchor, StringComparison.OrdinalIgnoreCase)));
        if (!reached) return Verdict.UntrustedChain;
        return revocationReachable ? Verdict.Trusted : Verdict.RevocationUnknown;
    }

    // Reads the publisher and the chain from the file's own signature. Names only: nothing here can produce
    // a key, a serial or a token, which matters because the result is written to the diagnostics log.
    //
    // The pragma is deliberate. .NET 10 marks CreateFromSignedFile obsolete but offers no replacement for
    // Authenticode: reflection over X509Certificate2 and X509CertificateLoader finds only PEM and PKCS#12
    // loaders, and going straight to CryptQueryObject was tried here and refused the real signed release with
    // 0x80092009 (CRYPT_E_UNEXPECTED_ENCODING). The helper is maintained, does the same query, and this is the
    // lesser risk - the security decision is made by WinVerifyTrust above, and a failed read here yields no
    // publisher name, which Judge refuses.
#pragma warning disable SYSLIB0057
    internal static (string? Publisher, IReadOnlyList<string> Chain) ReadIdentity(string path)
    {
        try
        {
            using var signed = X509Certificate.CreateFromSignedFile(path);
            using var certificate = X509CertificateLoader.LoadCertificate(signed.Export(X509ContentType.Cert));
            using var chainBuilder = new X509Chain
            {
                // NoCheck: revocation was already answered, over the whole chain, by wintrust above. This chain
                // exists only to name the issuers, so asking Windows a second revocation question here would
                // repeat network work while the user waits at a dialog - and Offline is not a milder word for
                // "skip it": its documented meaning is that revocation is judged from cached data only, which is
                // a second judgement, made with whatever that machine happens to have cached.
                ChainPolicy = { RevocationMode = X509RevocationMode.NoCheck, UrlRetrievalTimeout = TimeSpan.FromSeconds(5) },
            };
            // Use the embedded intermediates even when the issuer cache is cold and AIA is unavailable.
            // ExtraStore supplies chain candidates, not trust anchors. WinVerifyTrust still decides validity.
            var embedded = new X509Certificate2Collection();
            try
            {
                embedded.Import(path);
                chainBuilder.ChainPolicy.ExtraStore.AddRange(embedded);
                chainBuilder.Build(certificate);
                var names = chainBuilder.ChainElements.Cast<X509ChainElement>()
                    .Select(e => CommonName(e.Certificate.Subject))
                    .Where(n => n.Length > 0)
                    .ToList();
                return (CommonName(certificate.Subject), names);
            }
            finally
            {
                foreach (var item in embedded) item.Dispose();
            }
        }
        catch (CryptographicException)
        {
            // A file wintrust called signed but whose blob this cannot parse. Judge will see no publisher
            // and refuse it; an exception here would be an updater that crashes instead of one that refuses.
            return (null, []);
        }
    }
#pragma warning restore SYSLIB0057

    // The one name the policy compares, taken from the subject's first RDN. Subjects are printed
    // "CN=..., O=..., ..." by Windows, and every name this class trusts is a plain common name.
    static string CommonName(string subject)
    {
        var first = subject.Split(',')[0];
        return first.StartsWith("CN=", StringComparison.OrdinalIgnoreCase) ? first[3..].Trim() : first;
    }

    // Asks Windows whether the file's signature is valid, with the chain checked for revocation and MD2/MD4
    // hashes refused. No expiry question is added on top: when a counter-signed timestamp is present, which
    // every release measured here has, the whole evaluation is made at signing time - that is what keeps an
    // installed file verifying after its three-day certificate dies.
    static int WinVerify(string path, out bool revoked, out bool revocationReachable)
    {
        revoked = revocationReachable = false;
        var fileInfo = new WinTrustFileInfo
        {
            Size = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            FilePath = path,
        };
        var data = new WinTrustData
        {
            Size = (uint)Marshal.SizeOf<WinTrustData>(),
            PolicyCallbackData = IntPtr.Zero,
            SipClientData = IntPtr.Zero,
            UiChoice = WtdUiNone,
            RevocationChecks = WtdRevokeWholeChain,
            UnionChoice = WtdChoiceFile,
            FileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>()),
            StateAction = WtdStateActionIgnore,
            StateData = IntPtr.Zero,
            UrlReference = IntPtr.Zero,
            ProvFlags = WtdRevocationCheckChain | WtdDisableMd2Md4,
            UiContext = 0,
            UiContextString = IntPtr.Zero,
        };
        try
        {
            Marshal.StructureToPtr(fileInfo, data.FileInfo, false);
            var hr = WinVerifyTrust(IntPtr.Zero, ref GuidGenericVerifyV2, ref data);
            revoked = hr == CryptERevoked;
            revocationReachable = hr != CryptERevocationOffline;
            return hr;
        }
        finally
        {
            Marshal.DestroyStructure<WinTrustFileInfo>(data.FileInfo);
            Marshal.FreeHGlobal(data.FileInfo);
        }
    }

    // Asks Windows the question this class exists for, then applies the identity policy to what it read.
    public static Result Verify(string path)
    {
        try
        {
            var hr = WinVerify(path, out var revoked, out var revocationReachable);
            var (publisher, chain) = ReadIdentity(path);
            if (revoked) return new Result(Verdict.Revoked, publisher ?? "", chain, Describe(hr));
            // "No signature at all" arrives as one of several hresults depending on how the file was built,
            // and every dev build hits it, so it gets its own verdict instead of an opaque Windows message.
            if (hr is TrustENoSignature or TrustESubjectFormUnknown or TrustEProviderUnknown)
                return new Result(Verdict.Unsigned, publisher ?? "", chain, Describe(hr));
            if (hr == TrustEBadFormat)
                return new Result(Verdict.Unreadable, publisher ?? "", chain, Describe(hr));
            // The signature was read, so let the policy decide from the names. hr can still be non-zero
            // here - the offline case, and a chain this Windows refuses - and the latter is what turns a
            // would-be Trusted into Failed below, because a publisher name on a chain Windows rejected is
            // precisely the combination that should not be waved through.
            var judged = Judge(true, revoked, publisher, chain, revocationReachable);
            if (judged == Verdict.Trusted && hr != 0) judged = Verdict.Failed;
            return new Result(judged, publisher ?? "", chain, Describe(hr));
        }
        catch (Exception e) when (e is CryptographicException or EntryPointNotFoundException or DllNotFoundException or ArgumentException or IOException)
        {
            return new Result(Verdict.Unreadable, "", [], e.Message);
        }
    }

    static string Describe(int hr) => hr == 0
        ? "signature verified"
        : $"0x{hr:x8} {new System.ComponentModel.Win32Exception(hr).Message}";

    // Whether a refusal can be talked out of. Deliberately narrower than an environment variable that works
    // everywhere: an update accepted in the background, with nobody watching, is exactly the silent install
    // this check was written to stop, so the escape hatch needs a person at the screen.
    internal static bool OverrideAllowed(bool interactive, string? overrideVariable) =>
        interactive && overrideVariable == "1";

    // Named here rather than spelled out at the call site, so that the one place which weakens this check is
    // as easy to find as the check itself. For the maintainer's own testing only - a release that needs this
    // variable to install is a release that must not be published.
    public const string OverrideVariable = "OCC_ALLOW_UNSIGNED_UPDATES";

    // The values below are taken from wintrust.h of the Windows 10 SDK (10.0.26100), not from recollection,
    // and each of the three that were originally wrong had a specific consequence:
    //
    //   WTD_UI_NONE is 2, not 1. With 1 (WTD_UI_ALL) wintrust asks the user, so the call blocked forever on a
    //   dialog nobody could see - the app would simply never come back from checking for an update.
    //   WTD_REVOCATION_CHECK_CHAIN is 0x40, not 0x4.
    //   WTD_STATEACTION_IGNORE is 0 and CLOSE is 2, and this one is the trap worth writing down: passing CLOSE
    //   (2) on a fresh struct - which reads like the tidy choice, and is what the "one-shot" wording in some
    //   documentation suggests - makes wintrust skip verification and return success. Measured: a text file
    //   renamed to .exe, an unsigned binary and a signed release all came back 0x00000000. IGNORE is the value
    //   that actually verifies; VERIFY would too but leaves state to close, so IGNORE also avoids the leak.
    const uint WtdUiNone = 2;
    const uint WtdRevokeWholeChain = 0x1;
    const uint WtdStateActionIgnore = 0x0;
    const uint WtdChoiceFile = 1;
    const uint WtdRevocationCheckChain = 0x40;
    const uint WtdDisableMd2Md4 = 0x2000;
    const int TrustENoSignature = unchecked((int)0x800B0100);
    const int TrustESubjectFormUnknown = unchecked((int)0x800B0104);
    const int TrustEProviderUnknown = unchecked((int)0x800B0105);
    const int TrustEBadFormat = unchecked((int)0x800B000C);
    const int CryptERevoked = unchecked((int)0x80092010);
    const int CryptERevocationOffline = unchecked((int)0x80092013);

    static Guid GuidGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WinTrustFileInfo
    {
        public uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    // WINTRUST_DATA, field for field. The layout is not guesswork: the union is declared as the one pointer it
    // holds, so the runtime inserts the same padding wintrust does, and cbStruct has to agree with it - on x64
    // this must be 88 bytes, and getting it wrong is not a clean failure but memory corruption in a system
    // library, which is why this struct is written from the header rather than from memory.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WinTrustData
    {
        public uint Size;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;      // fdwRevocationChecks: 0 = check the whole chain
        public uint UnionChoice;
        public IntPtr FileInfo;            // the union, holding WINTRUST_FILE_INFO*
        public uint StateAction;
        public IntPtr StateData;           // hWVTStateData
        public IntPtr UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public IntPtr UiContextString;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr windowHandle, ref Guid actionGuid, ref WinTrustData trustData);
}
