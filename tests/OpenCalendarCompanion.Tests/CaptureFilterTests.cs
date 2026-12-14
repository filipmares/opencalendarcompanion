using System.Reflection;
using Xunit;

namespace OpenCalendarCompanion.Tests;

// Which requests the WebView is asked to hand us at all. Whatever is not matched here is never offered to
// the code that reads Authorization headers, so this list is the first of the two checks and the only one
// that runs before anything is parsed.
public class CaptureFilterTests
{
    // WebView2's filter syntax is a literal match with '*' for any run of characters. This is the same
    // thing, so the cases below assert what the runtime will decide rather than what we hope it decides.
    static bool Matches(string pattern, string url)
    {
        int p = 0, u = 0, star = -1, mark = 0;
        while (u < url.Length)
        {
            if (p < pattern.Length && pattern[p] == url[u]) { p++; u++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = u; }
            else if (star >= 0) { p = star + 1; u = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    static bool AnyMatches(string url) => Companion.M365Origins.CaptureFilters().Any(f => Matches(f, url));

    // The shapes a real tenant was measured sending, plus the ones the previous broad patterns were there
    // for. If one of these stops matching, that request's token is lost and the popup goes blank with
    // nothing in the log to say why, which is the failure this step could have caused.
    [Theory]
    [InlineData("https://outlook.cloud.microsoft/owa/service.svc")]
    [InlineData("https://outlook.office.com/owa/service.svc?action=GetUserSettings")]
    [InlineData("https://outlook.cloud.microsoft/api/v2.0/me/calendarview?startDateTime=2026-12-03T00:00:00&$top=250")]
    [InlineData("https://outlook.office.com/api/v2.0/contact(s)/Photos(s)/$value")]
    [InlineData("https://outlook.office365.com/api/v2.0/me/messages")]
    [InlineData("https://outlook.office.com/search/api/v1/suggestions")]
    [InlineData("https://graph.microsoft.com/v1.0/users/me?$select=displayName")]
    [InlineData("https://presence.teams.microsoft.com/v1/me/presence")]
    public void ARequestWeNeedIsStillOfferedToUs(string url) => Assert.True(AnyMatches(url), $"no filter matched {url}");

    // The point of the step. Before, "*/owa/service.svc*" matched any host on the internet, and a page the
    // sign-in window drifted to could put a bearer token in front of us; the check that used to reject it
    // ran afterwards, on parsed data.
    [Theory]
    [InlineData("https://evil.example/owa/service.svc")]
    [InlineData("https://evil.example/api/v2.0/me/calendarview")]
    [InlineData("https://evil.example/search/api/v1/suggestions")]
    [InlineData("https://evil.example/v1.0/users/me")]
    // Subdomain wildcards sit in front of a dot, so a suffix trick cannot satisfy them.
    [InlineData("https://outlook.office.com.evil.test/api/v2.0/me")]
    [InlineData("https://graph.microsoft.com.evil.test/v1.0/users/me")]
    [InlineData("https://notoutlook.office.com/api/v2.0/me")]
    // Not https: a bearer token never travels in the clear, and neither should a filter for one.
    [InlineData("http://outlook.office.com/api/v2.0/me")]
    public void ARequestFromAnywhereElseIsNotOfferedToUs(string url) => Assert.False(AnyMatches(url), $"a filter matched {url}");

    [Fact]
    public void EveryFilterIsAnchoredToAHostAndAPath()
    {
        var trusted = TrustedHosts("Outlook", "Graph", "Presence");
        foreach (var filter in Companion.M365Origins.CaptureFilters())
        {
            Assert.StartsWith("https://", filter);
            var host = filter["https://".Length..].Split('/')[0];
            // Either a host we trust or one of its subdomains - nothing looser. This is the assertion that
            // would have failed on the list this replaced, whose patterns had no host in them at all.
            var bare = host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host;
            Assert.Contains(bare, trusted);

            // And it asks for a path, not for the whole host, except where the service is ours by name.
            var path = Uri.TryCreate(filter.Replace("*", "x"), UriKind.Absolute, out var u) ? u.AbsolutePath : null;
            Assert.NotNull(path);
            Assert.True(path!.Length > 1, $"filter {filter} covers a whole host");
        }
    }

    // The guard against the quiet kind of drift: someone adds a cloud host to M365Origins because a tenant
    // needs it, and the capture filters keep matching the old set, so that tenant's sign-in produces no
    // token and no error.
    [Fact]
    public void EveryHostThatCanYieldATokenHasAFilter()
    {
        foreach (var host in TrustedHosts("Outlook", "Graph", "Presence"))
        {
            var filters = Companion.M365Origins.CaptureFilters();
            Assert.Contains(filters, f => f.Contains($"://{host}/", StringComparison.Ordinal));
            Assert.Contains(filters, f => f.Contains($"://*.{host}/", StringComparison.Ordinal));
        }
    }

    // Sign-in hosts are loadable but never a token source - Classify reads nothing until an Outlook page is
    // up. Registering a filter for them would look harmless and start us reading handshake traffic.
    [Fact]
    public void NoFilterCoversASignInHost()
    {
        foreach (var host in TrustedHosts("SignIn"))
            Assert.DoesNotContain(Companion.M365Origins.CaptureFilters(), f => f.Contains(host, StringComparison.Ordinal));
    }

    static string[] TrustedHosts(params string[] fields) =>
        fields
            .Select(f => typeof(Companion.M365Origins).GetField(f, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null) as string[])
            .SelectMany(hosts => hosts!)
            .ToArray();
}
