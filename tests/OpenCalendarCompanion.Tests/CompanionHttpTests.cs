using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class CompanionHttpTests
{
    // These read as obvious, which is exactly why they are here: each one is a setting that is easy to
    // "improve" away while fixing something else.

    [Fact]
    public void DoesNotHoldCookies()
    {
        using var handler = CompanionHttp.NewHandler();

        Assert.False(handler.UseCookies);
        // CookieContainer is a lazily created property and is not null either way, so it proves nothing.
        // UseCookies is the switch that decides whether that container is ever consulted.
    }

    // HttpClient's default is 100 seconds. This is a tighter UX bound, not a fix for an infinite hang.
    [Fact]
    public void GivesUpOnASlowRequest()
    {
        using var client = CompanionHttp.NewClient();

        Assert.Equal(TimeSpan.FromSeconds(30), client.Timeout);
    }

    // The equivalent knob on SocketsHttpHandler is on SslOptions, not the HttpClientHandler property of
    // a similar name. Asserting null means "we never installed a bypass", which is the point.
    [Fact]
    public void ValidatesServerCertificatesTheNormalWay() =>
        Assert.Null(CompanionHttp.NewHandler().SslOptions.RemoteCertificateValidationCallback);

    // Measured on .NET 10: a redirect that changes host loses Authorization, so following redirects is
    // safe here. If this ever flips to false, re-measure before assuming the token is still protected.
    [Fact]
    public void FollowsRedirects() => Assert.True(CompanionHttp.NewHandler().AllowAutoRedirect);
}
