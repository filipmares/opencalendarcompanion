using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class M365OriginsTests
{
    const string OutlookPage = "https://outlook.office.com/calendar/view/day";

    [Theory]
    [InlineData("https://outlook.office.com/api/v2.0/me/calendarview")]
    [InlineData("https://outlook.office.com/search/api/v1/suggestions")]
    [InlineData("https://outlook.office.com/PeopleGraphVx/v1.0/people/SMTP:a@b.test/fetchResizedPhoto/$value")]
    public void TakesOutlookTokensFromAnOutlookPage(string url) =>
        Assert.Equal(TokenResource.Outlook, M365Origins.Classify(new Uri(url), new Uri(OutlookPage)));

    [Fact]
    public void TakesGraphAndPresenceTokensByHostNameWhileOutlookIsLoaded()
    {
        var page = new Uri(OutlookPage);
        Assert.Equal(TokenResource.Graph, M365Origins.Classify(new Uri("https://graph.microsoft.com/v1.0/me"), page));
        Assert.Equal(TokenResource.Presence, M365Origins.Classify(new Uri("https://presence.teams.microsoft.com/v1/me/presence"), page));
    }

    // Outlook on the web is mid-migration between these two hosts and a page on one may call the
    // other, so we accept the pair rather than insisting on one origin. Both sides are still hosts we
    // chose; see the comment on Classify.
    [Theory]
    [InlineData("https://outlook.office.com/calendar/view/day", "https://outlook.cloud.microsoft/api/v2.0/me")]
    [InlineData("https://outlook.cloud.microsoft/people/", "https://outlook.office365.com/api/v2.0/me")]
    public void AcceptsTheKnownOutlookHostsTogetherDuringTheMigration(string page, string request) =>
        Assert.Equal(TokenResource.Outlook, M365Origins.Classify(new Uri(request), new Uri(page)));

    [Theory]
    [InlineData("https://login.microsoftonline.com/common/oauth2/authorize")]
    [InlineData("https://login.windows.net/tenant/oauth2/authorize")]
    [InlineData("about:blank")]
    public void ReadsNothingWhileADocumentWeDidNotPinIsLoaded(string page)
    {
        var p = new Uri(page);
        Assert.Null(M365Origins.Classify(new Uri("https://outlook.office.com/api/v2.0/me"), p));
        Assert.Null(M365Origins.Classify(new Uri("https://graph.microsoft.com/v1.0/me"), p));
        Assert.Null(M365Origins.ApiBaseFor(new Uri("https://outlook.office.com/api/v2.0/me"), p));
    }

    [Theory]
    // A suffix that merely starts with a real host.
    [InlineData("https://outlook.office.com.evil.test/api")]
    // A prefix that merely ends with a real host.
    [InlineData("https://notoutlook.office.com/api")]
    // Credentials make evil.test the actual host.
    [InlineData("https://outlook.office.com@evil.test/api")]
    // The real host only somewhere inside the URL.
    [InlineData("https://evil.test/?next=https://outlook.office.com/api/v2.0/me")]
    // Never a token over plain http.
    [InlineData("http://outlook.office.com/api/v2.0/me")]
    [InlineData("https://graph.microsoft.com.evil.test/v1.0/me")]
    [InlineData("https://evil.test/presence.teams.microsoft.com")]
    public void IgnoresTokensAddressedToAnyOtherOrigin(string url) =>
        Assert.Null(M365Origins.Classify(new Uri(url), new Uri(OutlookPage)));

    // The page is the anchor, so it has to be trustworthy too. This cannot happen while NavigationStarting
    // pins the WebView, and that is exactly why the pinning is load-bearing rather than decorative.
    [Fact]
    public void IgnoresEverythingWhenTheLoadedPageIsNotOurs()
    {
        var evil = new Uri("https://evil.test/phishing");
        Assert.Null(M365Origins.Classify(new Uri("https://outlook.office.com/api/v2.0/me"), evil));
        Assert.Null(M365Origins.ApiBaseFor(new Uri("https://outlook.office.com/api/v2.0/me"), evil));
    }

    [Fact]
    public void ApiBaseIsTheOriginWithoutPathOrQuery() =>
        Assert.Equal("https://outlook.office.com",
            M365Origins.ApiBaseFor(new Uri("https://outlook.office.com/api/v2.0/me/calendarview?startDateTime=2026-05-04T00:00:00"), new Uri(OutlookPage)));

    [Theory]
    // The app's own entry points.
    [InlineData("https://outlook.office.com/calendar/view/day", true)]
    [InlineData("https://outlook.office365.com/people/", true)]
    [InlineData("https://outlook.cloud.microsoft/calendar/view/day", true)]
    // Sign-in has to be reachable or MFA and conditional access can never complete.
    [InlineData("https://login.microsoftonline.com/common/oauth2/authorize", true)]
    [InlineData("https://login.windows.net/common/oauth2/authorize", true)]
    [InlineData("https://login.microsoftonline.com/tenant-id/saml2", true)]
    // What we navigate to ourselves to release Outlook's memory.
    [InlineData("about:blank", true)]
    // Everything else stays put, including schemes that carry no host.
    [InlineData("https://evil.test/", false)]
    [InlineData("https://outlook.office.com.evil.test/", false)]
    [InlineData("https://login.microsoftonline.com.evil.test/", false)]
    [InlineData("http://outlook.office.com/calendar/", false)]
    [InlineData("file:///C:/Users/you/x.html", false)]
    [InlineData("data:text/html,<script>alert(1)</script>", false)]
    [InlineData("javascript:alert(1)", false)]
    public void SignInWindowNavigatesOnlyWhereWeAllowIt(string url, bool allowed) =>
        Assert.Equal(allowed, M365Origins.MayNavigate(new Uri(url)));

    // Uri lowercases the scheme, so an uppercase one is not a way past the checks.
    [Fact]
    public void SchemesAreComparedWithoutCase()
    {
        Assert.True(M365Origins.MayNavigate(new Uri("HTTPS://outlook.office.com/calendar/")));
        Assert.Equal(TokenResource.Outlook, M365Origins.Classify(new Uri("HTTPS://outlook.office.com/api/v2.0/me"), new Uri(OutlookPage)));
    }

    [Theory]
    [InlineData(TokenResource.Outlook, "https://outlook.office.com")]
    [InlineData(TokenResource.Outlook, "https://outlook.cloud.microsoft")]
    [InlineData(TokenResource.Graph, "https://graph.microsoft.com")]
    [InlineData(TokenResource.Presence, "https://presence.teams.microsoft.com")]
    public void RecognisesAUrlAudienceNamedForTheResourceWeWant(string resource, string audience) =>
        Assert.Equal(M365Origins.AudienceMatch.Matches, M365Origins.AudienceFor(resource, [audience]));

    [Theory]
    [InlineData(TokenResource.Outlook, "https://graph.microsoft.com")]
    [InlineData(TokenResource.Graph, "https://outlook.office.com")]
    [InlineData(TokenResource.Graph, "https://presence.teams.microsoft.com")]
    public void SpotsAUrlAudienceNamedForADifferentResource(string resource, string audience) =>
        Assert.Equal(M365Origins.AudienceMatch.Contradicts, M365Origins.AudienceFor(resource, [audience]));

    // A token can be valid for several resources at once; one matching audience is enough.
    [Fact]
    public void OneMatchingAudienceOutweighsOthers() =>
        Assert.Equal(M365Origins.AudienceMatch.Matches,
            M365Origins.AudienceFor(TokenResource.Outlook, ["https://graph.microsoft.com", "https://outlook.office.com"]));

    [Theory]
    [InlineData(TokenResource.Outlook, "")]                                            // no audience claim
    [InlineData(TokenResource.Outlook, "00000002-0000-0ff1-ce00-000000000000")]        // a service id, not a URL
    [InlineData(TokenResource.Outlook, "https://some-service.we-do-not-model.test")]   // a URL we don't know
    public void SaysUnknownRatherThanGuessing(string resource, string audience) =>
        Assert.Equal(M365Origins.AudienceMatch.Unknown,
            M365Origins.AudienceFor(resource, audience.Length == 0 ? [] : [audience]));
}
