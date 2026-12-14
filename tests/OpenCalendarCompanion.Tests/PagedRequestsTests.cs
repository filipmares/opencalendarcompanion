using System.Text.Json.Nodes;
using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class PagedRequestsTests
{
    const string Page = "https://outlook.office.com/api/v2.0/me/calendarview?startDateTime=2026-05-04T00:00:00";

    [Fact]
    public void FollowsALinkOnTheSameOrigin() =>
        Assert.Equal("https://outlook.office.com/api/v2.0/me/calendarview?cursor=2",
            PagedRequests.Next("https://outlook.office.com/api/v2.0/me/calendarview?cursor=2", Page, 250, 2000));

    [Fact]
    public void ResolvesARelativeLinkAgainstThePageItCameFrom() =>
        Assert.Equal("https://outlook.office.com/api/v2.0/me/calendarview?cursor=2",
            PagedRequests.Next("calendarview?cursor=2", "https://outlook.office.com/api/v2.0/me/calendarview", 10, 2000));

    [Theory]
    // A response naming another host would have our bearer token sent there.
    [InlineData("https://attacker.test/next")]
    // A downgrade on an otherwise matching host.
    [InlineData("http://outlook.office.com/api/v2.0/me/calendarview?cursor=2")]
    // A host that merely ends like ours.
    [InlineData("https://outlook.office.com.attacker.test/next")]
    [InlineData("ftp://outlook.office.com/next")]
    [InlineData("")]
    [InlineData(null)]
    public void StopsWhenTheLinkLeavesTheOrigin(string? link) =>
        Assert.Null(PagedRequests.Next(link, Page, 10, 2000));

    // A relative link is resolved against the page that carried it, so even nonsense stays on our
    // origin and simply comes back empty-handed. Worth pinning: the check is about the origin, not
    // about whether the link looks well formed.
    [Fact]
    public void KeepsAJunkRelativeLinkOnOurOwnOrigin()
    {
        var next = PagedRequests.Next("not a url", Page, 10, 2000);

        Assert.NotNull(next);
        Assert.StartsWith("https://outlook.office.com/", next);
    }

    [Fact]
    public void StopsAtTheCeilingRatherThanPagingForever()
    {
        var link = "https://outlook.office.com/api/v2.0/me/calendarview?cursor=2";

        Assert.NotNull(PagedRequests.Next(link, Page, 499, 500));
        Assert.Null(PagedRequests.Next(link, Page, 500, 500));
    }

    [Fact]
    public void ReadsTheLinkFromADecodedResponse() =>
        Assert.NotNull(PagedRequests.Next(JsonNode.Parse("""{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/users('a')/directReports?$skiptoken=B"}"""),
            "https://graph.microsoft.com/v1.0/users('a')/directReports", 1, 500));

    // Shapes vary by tenant and endpoint version, so a missing or oddly typed link must stop paging
    // rather than throw on the way.
    [Theory]
    [InlineData("""{"value":[]}""")]
    [InlineData("""{"@odata.nextLink":null}""")]
    [InlineData("""{"@odata.nextLink":42}""")]
    [InlineData("""{"@odata.nextLink":{"url":"https://graph.microsoft.com/x"}}""")]
    public void StopsQuietlyOnAMissingOrOddlyShapedLink(string json) =>
        Assert.Null(PagedRequests.Next(JsonNode.Parse(json), "https://graph.microsoft.com/v1.0/me", 1, 500));
}
