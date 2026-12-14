using System.Text.Json;
using System.Text.Json.Nodes;

namespace Companion;

// Decides whether a service's @odata.nextLink is worth following.
//
// The link comes back in a response body, so following it blindly means sending our bearer token to
// whichever absolute URL a response happened to name. That is not covered by the framework's habit of
// dropping Authorization on cross-host redirects, which only applies to 3xx responses: a nextLink is a
// fresh request we build ourselves. So the link has to stay on the origin that served the page it came
// with, or we stop paging.
public static class PagedRequests
{
    // Reads the link out of a decoded response, tolerating the shapes Microsoft actually returns: the
    // property is often absent and occasionally not a string at all.
    public static string? Next(JsonNode? page, string requestUrl, int collected, int maxItems) =>
        Next(page, requestUrl, collected, maxItems, out _);

    public static string? Next(JsonNode? page, string requestUrl, int collected, int maxItems, out bool truncated)
    {
        var link = page is JsonObject o && o["@odata.nextLink"] is { } v && v.GetValueKind() == JsonValueKind.String ? (string?)v : null;
        truncated = collected >= maxItems && !string.IsNullOrWhiteSpace(link);
        return Next(link, requestUrl, collected, maxItems);
    }

    public static string? Next(string? nextLink, string requestUrl, int collected, int maxItems)
    {
        if (string.IsNullOrWhiteSpace(nextLink) || collected >= maxItems) return null;
        if (!Uri.TryCreate(new Uri(requestUrl), nextLink, out var next)) return null; // not a URL at all
        return IsSameOrigin(next, requestUrl) ? next.ToString() : null;
    }

    // https on the same host and port that served the previous page. Scheme is compared explicitly so a
    // downgrade to http cannot slip through on an otherwise matching host.
    static bool IsSameOrigin(Uri next, string requestUrl) =>
        string.Equals(next.Scheme, "https", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(next.Authority, new Uri(requestUrl).Authority, StringComparison.OrdinalIgnoreCase);
}
