using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

// What the probe writes. It runs on every request the WebView reports, which makes it the one log mode
// where a careless format would copy other people's names and addresses out of a stranger's tenant and
// into a file that gets attached to a bug report.
public class ProbeLineTests
{
    // The reason the probe exists: without it, a call that carries no Authorization header leaves no trace
    // at all, so "this page never calls Graph" and "this page called Graph and we could not read a token
    // from it" are the same line in the log - the ambiguity that made the org chart's missing token
    // unanswerable.
    [Fact]
    public void TellsApartARequestWithAHeaderFromOneWithout()
    {
        Assert.Contains("without an Authorization header", OwaTokenProvider.ProbeLine("https://graph.microsoft.com/v1.0/users/me", authorized: false));
        Assert.Contains("with an Authorization header", OwaTokenProvider.ProbeLine("https://graph.microsoft.com/v1.0/users/me", authorized: true));
    }

    [Fact]
    public void NamesTheHostAndTheFirstPathSegment()
    {
        var line = OwaTokenProvider.ProbeLine("https://graph.microsoft.com/v1.0/users/me/manager?$select=displayName", authorized: false);
        Assert.Contains("graph.microsoft.com", line);
        Assert.Contains("v1.0", line);
    }

    // The guarantee that makes the chattiness acceptable. A person card is fetched by address and a
    // colleague's name is one segment deeper, so a format that kept the path would put the signed-in
    // user's coworkers into the log - people who never agreed to anything being traced.
    [Theory]
    [InlineData("https://graph.microsoft.com/v1.0/users/someone@contoso.com")]
    [InlineData("https://graph.microsoft.com/v1.0/users('a.person@contoso.com')/manager")]
    [InlineData("https://outlook.cloud.microsoft/owa/service.svc?action=GetUserSettings&id=259%3AMEMBER")]
    [InlineData("https://presence.teams.microsoft.com/v1/me/presence?api-version=2024-01&caller=a.person@contoso.com")]
    public void NeverCopiesAnAddressOrAQueryOutOfTheUrl(string url)
    {
        var line = OwaTokenProvider.ProbeLine(url, authorized: false);
        Assert.DoesNotContain("contoso.com", line);
        Assert.DoesNotContain("a.person", line);
        Assert.DoesNotContain("someone@", line);
        Assert.DoesNotContain("api-version", line);
        Assert.DoesNotContain("action=", line);
    }

    // Belt and braces beside the drop-the-query rule: whatever the probe is given, sanitising leaves no
    // token shape behind, so a future format change cannot quietly start writing one.
    [Fact]
    public void EvenSanitisedItCarriesNoToken()
    {
        const string jwt = "eyJhbGciOiJSUzI1NiJ9.eyJhdWQiOiJvdXQifQ.ZmFrZS1zaWduYXR1cmUtdmFsdWUtdGhhdC1sb29rcy1yZWFs";
        var line = DiagnosticLog.Sanitise(OwaTokenProvider.ProbeLine($"https://graph.microsoft.com/v1.0/tokens?value={jwt}", authorized: true));
        Assert.DoesNotContain(jwt, line);
    }

    [Fact]
    public void AnUnparseableUrlIsStillALineAndNotACrash()
    {
        // The probe runs on the same event that hands us tokens; nothing it does may stop that.
        var line = OwaTokenProvider.ProbeLine("not a url at all", authorized: false);
        Assert.Contains("could not parse", line);
    }

    [Fact]
    public void AUrlWithNoPathStillReadsAsAHost()
    {
        var line = OwaTokenProvider.ProbeLine("https://graph.microsoft.com", authorized: false);
        Assert.Contains("graph.microsoft.com", line);
        Assert.DoesNotContain("…/…", line);
    }
}
