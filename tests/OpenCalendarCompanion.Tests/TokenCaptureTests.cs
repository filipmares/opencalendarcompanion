using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

// Which of the tokens the sign-in WebView happens to see may answer which request. This is the part of
// the sign-in flow that a first run decides, and both cases below are readings of a real first sign-in
// on a live tenant, traced with OCC_DEVTOOLS=1.
public class TokenCaptureTests
{
    [Fact]
    public async Task UnsupportedSignInEndsAllWaitsAndOnlyAnExplicitRetryStartsAnotherLoad()
    {
        var waits = new OwaTokenProvider.SignInWaits();
        var loads = 0;
        Task<string> Request(string resource) => waits.Request(resource, 0, () => loads++);
        var first = Request(TokenResource.Outlook);
        var second = Request(TokenResource.Graph);
        Assert.Same(first, Request(TokenResource.Outlook));
        Assert.True(waits.Block());
        Assert.False(waits.Block());
        foreach (var task in new[] { first, second, Request(TokenResource.Graph) })
        {
            Assert.True(task.IsFaulted);
            var error = await Assert.ThrowsAsync<UserFacingException>(() => task);
            Assert.Contains("Switch account", FriendlyError.Message(error));
        }
        Assert.Equal(0, waits.Count);
        Assert.Equal(1, loads);

        waits.AllowRetry();
        var retry = Request(TokenResource.Graph);
        Assert.Equal(2, loads);
        Assert.Null(waits.Take(TokenResource.Graph, 0));
        waits.Take(TokenResource.Graph, 1)!.SetResult("synthetic");
        Assert.Equal("synthetic", await retry);
    }

    static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    static OwaTokenProvider.Captured Token(long epoch, long seq, DateTimeOffset expires) =>
        new("Bearer token", expires, epoch, seq);

    // The first thing Outlook on the web sends a bearer token with is the contact photo batch, about
    // four seconds after the page loads and while the person is still reading the sign-in page. It goes
    // to outlook.office.com and its audience is outlook.office.com, so nothing about where it is
    // addressed marks it as wrong for a calendar. In the first reading the popup was opened a minute
    // later, and the wait for a calendar token was handed that photo token from the cache, which the
    // calendar API refused as an app that doesn't request the right permissions - and the app asked
    // them to sign in again, for nothing, because they already had.
    [Fact]
    public void ATokenThatWasAlreadyThereIsNotAnAnswerToANewWait()
    {
        long photoTokenSeq = 1;
        long waitBeganAfter = 1; // the popup opened a minute later, with the photo token in the cache
        Assert.False(OwaTokenProvider.Answers(photoTokenSeq, waitBeganAfter));

        // The calendar token of the same session arrives some time after the person signs in.
        Assert.True(OwaTokenProvider.Answers(2, waitBeganAfter));
    }

    // The second reading: the popup was opened while the sign-in page was still up, so the wait was
    // already pending when the photo token came in, and the real calendar token arrived during the same
    // page load, half a minute later. A rule that only accepted a token from a later page load would
    // have left this person staring at a spinner after signing in successfully, so a token that lands
    // while the wait is open answers it even when the page never changed.
    [Fact]
    public void ATokenThatArrivesWhileSomebodyIsWaitingAnswersTheWait()
    {
        long waitBeganBeforeAnything = 0;
        Assert.True(OwaTokenProvider.Answers(1, waitBeganBeforeAnything)); // the photo token, wrong but first
        Assert.True(OwaTokenProvider.Answers(2, waitBeganBeforeAnything)); // and the calendar token after it
    }

    [Fact]
    public void ATokenFromASupersededLoadIsNeverHandedOut()
    {
        // Cached while load 4 was up. Load 5 has since replaced the page, so the account that token
        // belongs to may not be the one in the WebView any more.
        var cached = Token(epoch: 4, seq: 7, expires: Now.AddMinutes(20));
        Assert.False(OwaTokenProvider.Usable(cached, epoch: 5, now: Now));

        // The same token while its own load is the current one is fine.
        Assert.True(OwaTokenProvider.Usable(cached, epoch: 4, now: Now));
    }

    [Fact]
    public void ATokenIsStaleBeforeItsOwnExpiry()
    {
        // Refreshing in the last five minutes is what keeps a long-open popup from failing on a token
        // that dies in the middle of a request.
        var cached = Token(epoch: 1, seq: 1, expires: Now.AddMinutes(4));
        Assert.False(OwaTokenProvider.Usable(cached, epoch: 1, now: Now));
        Assert.True(OwaTokenProvider.Usable(cached, epoch: 1, now: Now.AddMinutes(-10)));
    }

    [Fact]
    public void ATokenWithoutAnExpiryClaimStillGoesStale()
    {
        // A token whose claims we could not read is stored with a made-up expiry rather than dropped, so
        // it has to age out like any other.
        var cached = Token(epoch: 2, seq: 1, expires: Now.AddMinutes(-1));
        Assert.False(OwaTokenProvider.Usable(cached, epoch: 2, now: Now));
    }
}
