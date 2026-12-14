namespace Companion;

// Where this app is willing to take a token from, and where its sign-in WebView is allowed to go.
//
// We read the Authorization headers that Outlook on the web sends to its own services. Which of those
// headers are ours used to be decided by "did anything at all send a bearer token", which meant one
// request from an unrelated frame could hand us somebody else's credential and, worse, make that
// origin the base URL for every calendar, people and photo request that followed.
//
// The rule now needs both ends to be known: the page we loaded must itself be a known Outlook origin
// - which only holds because the WebView pins its own navigation - and the request must be addressed to
// a known Outlook host. Nothing at all is read while the document is still a sign-in page.
//
// The lists below are not the trust decision on their own - the pinning in OwaTokenProvider is what
// gives the page origin its meaning. They are (a) the origins the sign-in WebView may load and (b) the
// two cross-origin services we call by name.
public static class M365Origins
{
    // Outlook on the web entry points, in both current host names.
    static readonly string[] Outlook = ["outlook.office.com", "outlook.office365.com", "outlook.cloud.microsoft"];

    // Microsoft sign-in hosts. The hidden WebView has to reach these, or a tenant that needs MFA, a
    // consent prompt or a conditional-access hop can never finish signing in. Allowed to load, but not
    // trusted for tokens - Classify reads nothing until an Outlook page is up. Short on purpose:
    // cancelling everything else is what keeps this window from becoming an attacker's page, so a new
    // sign-in host has to earn its place with a real flow behind it.
    static readonly string[] SignIn =
    [
        "login.microsoftonline.com",
        "login.windows.net",
        "login.microsoft.com",
        "guest.login.microsoft.com",
        "account.live.com",
    ];

    // Called by name rather than by origin, because Graph is not same-origin with Outlook. Commercial
    // cloud only: GCC High, DoD and 21Vianet use other hosts and are out of scope by decision.
    static readonly string[] Graph = ["graph.microsoft.com"];

    // Captured but not read by any caller today. It is on the list because Teams presence is a service the
    // People UI is meant to use, and naming the host here is what makes a presence token classify as one of
    // ours; leave it out and the same token arrives as an unknown origin and gets refused.
    static readonly string[] Presence = ["presence.teams.microsoft.com"];

    static readonly (string Resource, string[] Hosts)[] Resources =
    [
        (TokenResource.Outlook, Outlook), (TokenResource.Graph, Graph), (TokenResource.Presence, Presence),
    ];

    // How well a token's audience fits the resource we would use it for.
    public enum AudienceMatch
    {
        // The audience names one of our resources, and it is the one we asked for.
        Matches,
        // The audience names one of our resources, but a different one: this token would be replayed
        // across services.
        Contradicts,
        // We cannot tell. Most Microsoft tokens carry an audience identifier that is not a URL, and we
        // do not know those identifiers, so "unknown" is the truthful answer far more often than not.
        Unknown,
    }

    // Checks the audience claim, as far as it can be checked without a table of Microsoft's internal
    // service identifiers. URL-shaped audiences are judged; anything else is Unknown rather than
    // assumed to be fine or assumed to be hostile.
    //
    // Deliberately not enforced yet. Rejecting on Unknown would break sign-in, because we cannot
    // enumerate the identifiers Microsoft mints per service from here, and a wrong guess is an app that
    // no longer works. OwaTokenProvider traces the verdict instead, so the real values can be collected
    // from a live tenant and this can be turned into a rule with evidence behind it.
    public static AudienceMatch AudienceFor(string resource, IReadOnlyList<string> audiences)
    {
        // A token valid for several resources is valid for all of them, so one matching audience wins
        // over any number of audiences belonging to other services.
        var contradiction = AudienceMatch.Unknown;
        foreach (var audience in audiences)
        {
            if (!Uri.TryCreate(audience, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) continue;
            foreach (var (name, hosts) in Resources)
            {
                if (!On(uri, hosts)) continue;
                if (name == resource) return AudienceMatch.Matches;
                contradiction = AudienceMatch.Contradicts;
            }
        }

        return contradiction;
    }

    // The URL patterns the WebView is asked to report requests for. This lives next to the host lists
    // rather than as literals where the filter is registered, for two reasons. The list used to be
    // host-free - "*/owa/service.svc*", "*/api/v2.0/*" - so whatever page the sign-in window ended up on
    // could offer us its Authorization header, and Classify would refuse it only after we had looked at
    // it. And a filter has to stay in step with the allowlists above: one broader than them inspects
    // traffic it should never see, one narrower quietly stops the app working, and neither shows up in a
    // test because both are WebView2 configuration.
    //
    // Both the bare host and its subdomains are listed, because that is what On() accepts: dropping the
    // subdomain forms would narrow trust further than we decided, and a tenant whose Outlook is served
    // from a regional host would stop getting tokens with nothing in the log to explain it. The wildcard
    // sits in front of a dot, so "outlook.office.com.evil.test" still fails.
    //
    // The paths are the shapes that actually carry a token we use, as measured against a real tenant: the
    // OWA service endpoint and the REST surface under /api/v2.0 for calendar, people and photos, plus the
    // search endpoint. Graph and presence are called by name, so their whole host is theirs.
    public static IReadOnlyList<string> CaptureFilters()
    {
        var filters = new List<string>();
        foreach (var host in Outlook)
            foreach (var path in new[] { "/owa/service.svc*", "/api/v2.0/*", "/search/api/*" })
            {
                filters.Add($"https://{host}{path}");
                filters.Add($"https://*.{host}{path}");
            }
        foreach (var host in Graph.Concat(Presence))
        {
            filters.Add($"https://{host}/*");
            filters.Add($"https://*.{host}/*");
        }
        return filters;
    }

    // What the sign-in WebView may load in its top frame. Cancelling everything else is what makes
    // the page origin a trust anchor: if the page cannot leave this set, no third-party document can
    // ever become it. Only about: is allowed outside the list, because we navigate the view there
    // ourselves to release Outlook's memory. Every other scheme - file:, data:, javascript: - is
    // cancelled rather than reasoned about.
    public static bool MayNavigate(Uri uri) => uri.Scheme == "about" || On(uri, Outlook) || On(uri, SignIn);

    // The resource a bearer token in this request is meant for, or null if it is not meant for us.
    // The null case is the point: callers must ignore the request rather than assume it is ours.
    //
    // Two conditions, not one. The request must be addressed to a known Outlook host, and the page we
    // loaded must be one too. The second half is what stops us reading tokens during the sign-in
    // handshake, when the document is still a login page, and it is what makes the navigation pinning
    // load-bearing rather than decorative.
    //
    // The two hosts need not be the same host. Outlook on the web is mid-migration from
    // outlook.office.com to outlook.cloud.microsoft, and a page on one may call the other; insisting
    // on same-origin would break those tenants for a benefit we already get from the pair check, since
    // neither side can be an origin we don't know.
    public static string? Classify(Uri request, Uri pageOrigin)
    {
        // Nothing is read until an Outlook page is loaded. Whatever the WebView sends during the
        // sign-in handshake is meant for the handshake, and a page we have not pinned is no anchor.
        if (!On(pageOrigin, Outlook)) return null;
        if (On(request, Graph)) return TokenResource.Graph;
        if (On(request, Presence)) return TokenResource.Presence;
        return On(request, Outlook) ? TokenResource.Outlook : null;
    }

    // The authority to use as the Outlook API base URL, or null when we would be sending our token to
    // an origin we have not agreed to. Never an origin merely observed in traffic.
    public static string? ApiBaseFor(Uri request, Uri pageOrigin) =>
        On(pageOrigin, Outlook) && On(request, Outlook) ? request.GetLeftPart(UriPartial.Authority) : null;

    // Exact host, or a subdomain of a listed host. The dot is required, so "outlook.office.com"
    // matches "mail.outlook.office.com" but never "outlook.office.com.evil.test" or
    // "notoutlook.office.com". https only: a bearer token never travels in clear, and Uri normalises
    // the scheme to lowercase so "HTTPS://..." is covered too.
    static bool On(Uri uri, string[] hosts) =>
        uri.Scheme == "https" && hosts.Any(h =>
            uri.Host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
}
