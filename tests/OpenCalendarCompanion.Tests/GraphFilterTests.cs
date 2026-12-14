using System.Net;
using Companion;
using OpenPeopleCompanion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

// A directory key gets quoted into an OData string literal, so one Replace("'", "''") is the only thing
// between a contact lookup and a filter chosen by whoever typed into the search box. That happens in two
// places in PeopleSource - GetUserAsync by key, DepartmentAsync by search text - and this is the proof that
// both of them escape rather than concatenate.
public class GraphFilterTests
{
    // Reaching the $filter branch takes a 404 from the direct lookup and an address-shaped key: that
    // fallback exists for email addresses, so the crafted value has to look like one.
    const string CraftedKey = "ada' or mail eq 'someone@contoso.test";

    [Fact]
    public async Task AQuoteInTheKeyStaysInsideTheStringLiteral()
    {
        var handler = new DirectoryHandler();
        using var client = new HttpClient(handler);
        var source = new PeopleSource(new StubTokens(), client);

        await source.OrgAsync(CraftedKey);

        // Every quote the caller supplied has been doubled, so the literal still runs from the first quote
        // the template writes to the last one and the injected text is data, not a second term.
        Assert.Equal("mail eq 'ada'' or mail eq ''someone@contoso.test'", Assert.Single(handler.Filters));
    }

    // The control: escaping must not mangle an address that needs none.
    [Fact]
    public async Task AnOrdinaryAddressIsQuotedAsItStands()
    {
        var handler = new DirectoryHandler();
        using var client = new HttpClient(handler);
        var source = new PeopleSource(new StubTokens(), client);

        await source.OrgAsync("ada@contoso.test");

        Assert.Equal("mail eq 'ada@contoso.test'", Assert.Single(handler.Filters));
    }

    // The department search is the second place a typed query reaches an OData filter, and it is not the same
    // code: a different template, its own escape, and the whole filter percent-encoded on the way out. Both
    // halves are pinned because either one alone still lets a query add a term.
    [Fact]
    public async Task AQuoteInTheDepartmentQueryStaysInsideTheStringLiteral()
    {
        var handler = new SearchHandler();
        using var client = new HttpClient(handler);
        var source = new PeopleSource(new StubTokens(), client);

        await source.SearchAsync("Research' or id ne '", 10);

        Assert.Equal("startsWith(department,'Research'' or id ne ''')", Assert.Single(handler.Filters));
    }

    // Outlook's own people search is the first thing a query reaches, and it goes out as JSON rather than as
    // part of a URL - so this says the department escape above is the one that matters here, not a second
    // place where the same string is assembled.
    sealed class SearchHandler : HttpMessageHandler
    {
        public List<string> Filters { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var encoded = uri.Query.TrimStart('?').Split('&').FirstOrDefault(p => p.StartsWith("$filter=", StringComparison.Ordinal));
            if (encoded != null) Filters.Add(Uri.UnescapeDataString(encoded["$filter=".Length..]));

            var json = uri.AbsolutePath.EndsWith("/users", StringComparison.Ordinal)
                ? """{"value":[]}"""
                : """{"Groups":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    sealed class DirectoryHandler : HttpMessageHandler
    {
        public List<string> Filters { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            // The value is escaped as a whole by the code under test, so it cannot contain a raw &.
            var encoded = uri.Query.TrimStart('?').Split('&').FirstOrDefault(p => p.StartsWith("$filter=", StringComparison.Ordinal));
            if (encoded != null) Filters.Add(Uri.UnescapeDataString(encoded["$filter=".Length..]));

            var filtered = uri.AbsolutePath.EndsWith("/users", StringComparison.Ordinal);
            var paged = uri.AbsolutePath.Contains("/directReports", StringComparison.Ordinal);
            var json = filtered
                ? """{"value":[{"id":"ada-1","displayName":"Ada Lovelace","mail":"ada@contoso.test"}]}"""
                : """{"value":[]}""";
            // Everything that is neither the $filter query nor a listing answers 404: that is the direct
            // lookup by key missing, which is what sends the code down the $filter path, and the manager
            // missing, which stops the chain walk after one step.
            return Task.FromResult(new HttpResponseMessage(filtered || paged ? HttpStatusCode.OK : HttpStatusCode.NotFound)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    sealed class StubTokens : ITokenProvider
    {
        public string Host => "https://outlook.office.com";
        public Task<string> GetTokenAsync(string resource = TokenResource.Graph) => Task.FromResult("Bearer test-token");
        public void Invalidate(string resource = TokenResource.Outlook) { }
    }
}
