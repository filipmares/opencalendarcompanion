using System.Net;
using System.Text;
using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class MeetingLinkTests
{
    [Theory]
    [InlineData("https://zoom.us/j/123")]
    [InlineData("https://company.zoom.us/j/123")]
    [InlineData("https://webex.com/meet/room")]
    [InlineData("https://company.webex.com/meet/room")]
    [InlineData("https://gotomeeting.com/join/123")]
    [InlineData("https://app.gotomeeting.com/join/123")]
    [InlineData("https://chime.aws/123")]
    public void RecognizesSupportedMeetingHosts(string url)
    {
        Assert.Equal(url, OutlookRestSource.FindJoinUrl($"Join: {url}."));
    }

    [Theory]
    [InlineData("https://attackerzoom.us/j/123")]
    [InlineData("https://attackerwebex.com/meet/room")]
    [InlineData("https://attackergotomeeting.com/join/123")]
    [InlineData("https://attackerchime.aws/123")]
    [InlineData("https://zoom.us.attacker.com/j/123")]
    public void RejectsLookalikeHosts(string url)
    {
        Assert.Null(OutlookRestSource.FindJoinUrl(url));
    }

    [Fact]
    public void RewritesLegacyOwaEventLinkToCalendarItemUrl()
    {
        Assert.Equal("https://outlook.office.com/calendar/applink/item/AAMk%2Bab%2Fc%3D",
            OutlookRestSource.CalendarItemUrl("https://outlook.office.com/owa/?itemid=AAMk%2Bab%2Fc%3D&exvsurl=1&path=/calendar/item"));
        Assert.Equal("https://example.com/x", OutlookRestSource.CalendarItemUrl("https://example.com/x"));
    }

    // The rewrite copies WebLink's scheme and host into a URL that later reaches the shell, and WebLink is a
    // field of an invitation. Rewriting fixes a shape, so a link that is cleartext or carries credentials is
    // passed on as it arrived rather than reproduced in a form the app built itself.
    [Theory]
    [InlineData("http://outlook.office.com/owa/?itemid=AAMk%2Bab%2Fc%3D&path=/calendar/item")]
    [InlineData("https://outlook.office.com@evil.test/owa/?itemid=AAMk%2Bab%2Fc%3D&path=/calendar/item")]
    public void LeavesAWebLinkItShouldNotRewriteAlone(string webLink)
    {
        Assert.Equal(webLink, OutlookRestSource.CalendarItemUrl(webLink));
    }

    [Theory]
    [InlineData("AAMk%2Bab%2Fc%3D")]
    [InlineData("AAMk%2Bab%2F")]
    public void NewOutlookUsesTheMailboxItemIdWithoutEscapingItTwice(string itemId)
    {
        var link = OutlookRestSource.CalendarItemUrl($"https://outlook.cloud.microsoft/owa/?itemid={itemId}&path=/calendar/item");
        Assert.Equal($"https://outlook.cloud.microsoft/calendar/applink/item/{itemId}",
            OutlookRestSource.NewOutlookLink(link + "?extra=value#fragment", "rest-id"));
    }

    [Fact]
    public async Task MissingEventLinksUseOnlyRealMailboxIds()
    {
        const string body = """
            {"value":[
              {"Id":"A/B+C="},{"Id":"ABC","WebLink":" "},{},
              {"WebLink":"https://outlook.office.com/owa/?itemid=XYZ"},
              {"Id":"DEF","WebLink":"https://outlook.office.com/calendar/"},
              {"Id":" ","WebLink":"https://outlook.office.com/calendar/applink/item//"}]}
            """;
        using var client = new HttpClient(new OneAnswerHandler(body));
        var source = new OutlookRestSource(new StaticTokens(), client);

        var events = (await source.GetAsync(DateTime.Today, DateTime.Today.AddDays(1))).Events;

        Assert.Equal("https://outlook.office.com/calendar/applink/item/A%2FB%2BC%3D", events[0].WebLink);
        Assert.Equal("https://outlook.office.com/calendar/applink/item/ABC", events[1].WebLink);
        Assert.Empty(events[2].Id);
        Assert.Null(events[2].WebLink);
        Assert.Empty(events[3].Id);
        Assert.Equal("https://outlook.office.com/calendar/applink/item/XYZ", events[3].WebLink);
        Assert.Equal("https://outlook.office.com/calendar/", events[4].WebLink);
        Assert.Equal("https://outlook.office.com/calendar/applink/item/DEF", events[4].OutlookLink);
        Assert.Empty(events[5].Id);
        Assert.Null(events[5].OutlookLink);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://outlook.office.com/calendar/")]
    [InlineData("https://outlook.office.com/calendar/applink/item/")]
    [InlineData("https://outlook.office.com/calendar/applink/item//")]
    [InlineData("https://outlook.office.com/calendar/applink/item/abc/")]
    [InlineData("https://outlook.office.com.evil.test/calendar/applink/item/other")]
    [InlineData("https://user@outlook.office.com/calendar/applink/item/other")]
    [InlineData("http://outlook.office.com/calendar/applink/item/other")]
    [InlineData("file:///C:/calendar.ics")]
    public void NewOutlookBuildsAnItemLinkFromTheIdInsteadOfForwardingOtherUrls(string? webLink)
    {
        Assert.Equal("https://outlook.office.com/calendar/applink/item/A%2FB%2BC%3D",
            OutlookRestSource.NewOutlookLink(webLink, "A/B+C="));
        Assert.Null(OutlookRestSource.NewOutlookLink(webLink, null));
    }

    [Theory]
    [InlineData("A/B+C=", "msteams://teams.microsoft.com/l/meeting/details?eventId=A-B_C=")]
    [InlineData(null, null)]
    public void TeamsLinkUsesTheEventIdWithTeamsAlphabet(string? id, string? expected)
    {
        Assert.Equal(expected, OutlookRestSource.TeamsLink(id));
    }

    // A Location URL is handed to the shell on one click, and the Location field of a meeting request is
    // written by whoever sent it. Any host may appear there - that is the feature - so what is insisted on is
    // https and no credentials, which rules out "https://outlook.office.com@evil.test/" as surely as a
    // lookalike host rules out a trusted-looking one.
    [Theory]
    [InlineData("https://riverside.fm/studio/hanselminutes", "https://riverside.fm/studio/hanselminutes")]
    [InlineData("Podcast studio: https://zencastr.com/abc123.", "https://zencastr.com/abc123")]
    [InlineData("https://outlook.office.com@evil.test/room", null)]
    [InlineData("http://localhost:8080/room", null)] // a room link that travels in clear is not a room link
    [InlineData("Conference Room B", null)]
    [InlineData("room@contoso.com", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///C:/temp/recording", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void RecognizesHttpsLocationUrlsOnly(string? location, string? expected)
    {
        Assert.Equal(expected, OutlookRestSource.FindLocationUrl(location));
    }

    // The OnlineMeeting.JoinUrl API field used to be used as it stood. It is no better than the free
    // text around it, because whoever sent the invitation controls both.
    [Theory]
    [InlineData("https://teams.microsoft.com/l/meetup-join/abc")]
    [InlineData("https://company.zoom.us/j/123")]
    [InlineData("https://meet.google.com/abc-def-ghi")]
    [InlineData("  https://teams.live.com/meet/98765  ")] // the field is trimmed, not rejected for padding
    public void AcceptsAJoinUrlFieldThatIsWhatItClaims(string url) =>
        Assert.Equal(url.Trim(), OutlookRestSource.SanitizeJoinUrl(url));

    [Theory]
    [InlineData("https://phishing.test/steal")]
    [InlineData("https://zoom.us.attacker.com/j/123")]
    // A meeting link that is only a parameter of somebody else's URL: the match would start inside the
    // value rather than at its beginning, so the value as a whole is not a join link.
    [InlineData("https://phishing.test/go?u=https://teams.microsoft.com/l/meetup-join/abc")]
    // A join link inside a sentence belongs to FindJoinUrl, not here.
    [InlineData("Join here: https://teams.microsoft.com/l/meetup-join/abc")]
    [InlineData("http://teams.microsoft.com/l/meetup-join/abc")] // https only
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void RejectsAJoinUrlFieldThatIsNotOne(string? url) => Assert.Null(OutlookRestSource.SanitizeJoinUrl(url));

    [Fact]
    public async Task AnEvilJoinUrlFieldFallsBackToALinkFoundInTheText()
    {
        var body = """
            {"value":[{"Id":"1","Subject":"Urgent","Start":{"DateTime":"2026-05-04T09:00:00"},
            "End":{"DateTime":"2026-05-04T10:00:00"},
            "OnlineMeeting":{"JoinUrl":"https://phishing.test/steal"},
            "Location":{"DisplayName":"Microsoft Teams Meeting https://company.zoom.us/j/999"}}]}
            """;
        using var client = new HttpClient(new OneAnswerHandler(body));
        var source = new OutlookRestSource(new StaticTokens(), client);

        var data = await source.GetAsync(DateTime.Today, DateTime.Today.AddDays(1));

        Assert.Equal("https://company.zoom.us/j/999", Assert.Single(data.Events).JoinUrl);
    }

    [Fact]
    public async Task AGenuineJoinUrlFieldIsKeptAsItStands()
    {
        var body = """
            {"value":[{"Id":"1","Subject":"Standup","Start":{"DateTime":"2026-05-04T09:00:00"},
            "End":{"DateTime":"2026-05-04T10:00:00"},
            "OnlineMeeting":{"JoinUrl":"https://teams.microsoft.com/l/meetup-join/abc"}}]}
            """;
        using var client = new HttpClient(new OneAnswerHandler(body));
        var source = new OutlookRestSource(new StaticTokens(), client);

        var data = await source.GetAsync(DateTime.Today, DateTime.Today.AddDays(1));

        Assert.Equal("https://teams.microsoft.com/l/meetup-join/abc", Assert.Single(data.Events).JoinUrl);
    }

    sealed class StaticTokens : Companion.ITokenProvider
    {
        public string Host => "https://outlook.office.com";
        public Task<string> GetTokenAsync(string resource = Companion.TokenResource.Outlook) => Task.FromResult("Bearer token");
        public void Invalidate(string resource = Companion.TokenResource.Outlook) { }
    }

    // The calendar view gets the fixture; the categories and calendar-list calls the source also makes are
    // answered with an empty list, so a test sees exactly the events it wrote and not the fixture parsed as
    // a calendar twice.
    sealed class OneAnswerHandler(string calendarJson) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var json = path.EndsWith("/MasterCategories", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("/me/calendars", StringComparison.OrdinalIgnoreCase)
                ? """{"value":[]}"""
                : calendarJson;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }

    // Upstream's own end-to-end check that a location which is a URL becomes the Join link and a plain-text
    // location does not. Kept as it arrived: our https-only rule is precisely what this has to pass, and the
    // address it uses is https, so nothing here was adapted - which is the useful part, that the rule and
    // the feature are still tested against the same expectation.
    [Fact]
    public async Task EventWithUrlLocationGetsJoinUrlAndPlainTextLocationDoesNot()
    {
        using var client = new HttpClient(new LocationEventsHandler());
        var source = new OutlookRestSource(new FakeTokenProvider(), client);

        var data = await source.GetAsync(DateTime.Today, DateTime.Today.AddDays(1));

        Assert.Equal("https://podcast.studio/rooms/tuesday", data.Events[0].JoinUrl);
        Assert.Null(data.Events[1].JoinUrl);
    }

    sealed class FakeTokenProvider : ITokenProvider
    {
        public string Host => "https://outlook.example";
        public Task<string> GetTokenAsync(string resource = TokenResource.Outlook) => Task.FromResult("Bearer token");
        public void Invalidate(string resource = TokenResource.Outlook) { }
    }

    sealed class LocationEventsHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.RequestUri!.AbsolutePath.EndsWith("/calendarview", StringComparison.Ordinal)
                ? """
                  {"value":[
                    {"Id":"a","Subject":"Podcast","Location":{"DisplayName":"https://podcast.studio/rooms/tuesday"},
                     "Start":{"DateTime":"2026-12-08T09:00:00"},"End":{"DateTime":"2026-12-08T10:00:00"}},
                    {"Id":"b","Subject":"Sync","Location":{"DisplayName":"Conference room 4"},
                     "Start":{"DateTime":"2026-12-08T11:00:00"},"End":{"DateTime":"2026-12-08T12:00:00"}}]}
                  """
                : """{"value":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
