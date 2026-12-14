using System.Net.Http;

namespace Companion;

// The HttpClient every companion app uses to call Microsoft, so the three cannot drift apart on the one
// setting that decides what leaks.
public static class CompanionHttp
{
    public static HttpClient Shared { get; } = NewClient();

    public static HttpClient NewClient() => new(NewHandler())
    {
        // HttpClient's own default is 100 seconds, which is not a hang but is still longer than the
        // popup should wait: it redraws every minute and says "Signing in..." after a second and a half.
        // The overall request timeout lives here, not on the handler - the handler only has
        // ConnectTimeout, which is a different and much narrower thing.
        Timeout = TimeSpan.FromSeconds(30),
    };

    public static SocketsHttpHandler NewHandler() => new()
    {
        // Session cookies belong to the WebView2 profile and to nothing else. This client authenticates
        // with a bearer token; letting it also hold and resend cookies would put a second, longer-lived
        // copy of the sign-in somewhere nobody is looking for it.
        UseCookies = false,

        // Left at the default on purpose: redirects are followed, and SocketsHttpHandler drops
        // Authorization when a redirect changes host - measured, not assumed. Do not "harden" this to
        // AllowAutoRedirect = false without re-measuring: following redirects is safe precisely because of
        // that drop, and switching it off would hand callers a 3xx where they expect data. The setting is
        // pinned by CompanionHttpTests.FollowsRedirects; the drop itself is what no test here can pin, since
        // it is HttpClient's behaviour rather than ours.
    };
}
